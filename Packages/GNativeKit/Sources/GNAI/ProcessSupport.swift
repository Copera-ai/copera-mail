import Foundation
import os

/// Running child processes: output capture with a deadline, and the helpers the CLI runner shares.
enum ProcessSupport {
    /// Why a capture did not produce an output.
    struct CaptureFailure: Error, Equatable {
        var reason: String
    }

    /// Every started child stays referenced here until its termination handler has run, so no code path can release a running `Process`
    /// (Swift may drop a local reference after its last use). Entries are removed by the handler, or by `disarm` when the start fails.
    private static let live = OSAllocatedUnfairLock<[ObjectIdentifier: Process]>(initialState: [:])

    /// Undoes `armTermination` for a child that never started.
    static func disarm(_ process: Process) {
        process.terminationHandler = nil
        live.withLock { _ = $0.removeValue(forKey: ObjectIdentifier(process)) }
    }

    /// Installs the termination handler and returns the stream that yields once when the child ends. Callers must wait on it (see
    /// `terminate`) before dropping the `Process`: Foundation throws an Objective-C exception (abort) when a `Process` that is still
    /// running is deallocated, which happens when a function returns right after `SIGKILL` but before the child is reaped.
    static func armTermination(_ process: Process) -> AsyncStream<Void> {
        let (exits, continuation) = AsyncStream<Void>.makeStream()
        let key = ObjectIdentifier(process)
        live.withLock { $0[key] = process }
        process.terminationHandler = { _ in
            // Released a moment later: the handler can run before Foundation marks the task as stopped, and releasing a task in that
            // window aborts (`-[NSConcreteTask dealloc]`).
            DispatchQueue.global().asyncAfter(deadline: .now() + .seconds(1)) {
                live.withLock { _ = $0.removeValue(forKey: key) }
            }
            continuation.yield()
            continuation.finish()
        }
        return exits
    }

    /// Waits (at most 1 s) until Foundation reports the task as stopped. The termination handler can run a moment before that, and
    /// reading `terminationStatus` or `terminationReason` in between raises "task still running" (an abort). Returns whether it is still running.
    @discardableResult
    static func settle(_ process: Process) async -> Bool {
        var polls = 0
        while process.isRunning, polls < 100 {
            try? await Task.sleep(for: .milliseconds(10))
            polls += 1
        }
        return process.isRunning
    }

    /// Kills the child and waits until it is reaped, so the `Process` can be released safely.
    /// Takes the `Process` itself and reads it after the wait, so Swift cannot release it earlier. Returns whether it is still running.
    @discardableResult
    static func terminate(_ process: Process, exits: AsyncStream<Void>) async -> Bool {
        kill(process.processIdentifier)
        _ = await waitForExit(exits, timeout: .seconds(5))
        return await settle(process)
    }

    /// Kills the child for good (SIGKILL); a pid that is gone is ignored.
    static func kill(_ pid: pid_t) {
        if pid > 0 { _ = Darwin.kill(pid, SIGKILL) }
    }

    /// An environment for the child: the inherited one without `remove`, with `PATH` widened to `dirs` (Node-based CLIs must find
    /// `node`).
    static func environment(dirs: [URL], remove: [String]) -> [String: String] {
        var environment = ProcessInfo.processInfo.environment
        for name in remove { environment[name] = nil }
        let home = environment["HOME"].map { URL(fileURLWithPath: $0) }
        let merged = AgentDiscovery.mergeDirs(process: dirs, login: [], home: home)
        environment["PATH"] = merged.map(\.path).joined(separator: ":")
        return environment
    }

    /// Why a script cannot start, found before trying: a `#!` line whose interpreter does not exist. (Foundation's `Process.run` can raise an
    /// Objective-C exception for that case instead of throwing, which no Swift code can catch.)
    static func preflight(_ program: URL) -> String? {
        guard let handle = try? FileHandle(forReadingFrom: program) else { return nil }
        defer { try? handle.close() }
        guard let head = try? handle.read(upToCount: 256), head.starts(with: Array("#!".utf8)) else { return nil }
        let line = String(bytes: head, encoding: .utf8)?.split(separator: "\n", maxSplits: 1, omittingEmptySubsequences: false).first ?? ""
        let interpreter = line.dropFirst(2).split(whereSeparator: \.isWhitespace).first.map(String.init) ?? ""
        guard !interpreter.isEmpty, !FileManager.default.fileExists(atPath: interpreter) else { return nil }
        return "bad interpreter: \(interpreter): no such file"
    }

    /// Starts `process`; retries when the executable was just written (`ETXTBSY`). Maps the failure to the CLI errors.
    static func start(_ process: Process, cli: String, program: URL) async throws(AIError) {
        if FileManager.default.fileExists(atPath: program.path), let reason = preflight(program) {
            throw .cliSpawnFailed(cli: cli, path: program.path, reason: reason)
        }
        var attempts = 0
        while true {
            do {
                try process.run()
                return
            } catch {
                if !FileManager.default.fileExists(atPath: program.path) {
                    disarm(process)
                    throw .cliNotFound(cli: cli, path: program.path)
                }
                attempts += 1
                if attempts >= 5 {
                    disarm(process)
                    throw .cliSpawnFailed(cli: cli, path: program.path, reason: describe(error))
                }
                try? await Task.sleep(for: .milliseconds(20))            }
        }
    }

    static func describe(_ error: any Error) -> String {
        let nsError = error as NSError
        if nsError.domain == NSPOSIXErrorDomain { return String(cString: strerror(Int32(nsError.code))) }
        return nsError.localizedDescription
    }

    /// Waits for the process to end. `exits` yields once from the termination handler.
    static func waitForExit(_ exits: AsyncStream<Void>, timeout: Duration) async -> Bool {
        await withTaskGroup(of: Bool.self) { group in
            group.addTask {
                for await _ in exits { return true }
                return true
            }
            group.addTask {
                try? await Task.sleep(for: timeout)
                return false
            }
            defer { group.cancelAll() }
            return await group.next() ?? false
        }
    }

    /// Runs the program and returns (exit succeeded, stdout and stderr together), or the reason it did not run or did not answer
    /// in time. stdin is empty.
    static func capture(
        _ program: URL, arguments: [String], environment: [String: String]?, timeout: Duration
    ) async -> Result<(succeeded: Bool, output: String), CaptureFailure> {
        let process = Process()
        process.executableURL = program
        process.arguments = arguments
        process.environment = environment
        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = pipe
        process.standardInput = FileHandle.nullDevice
        if let reason = preflight(program) { return .failure(CaptureFailure(reason: reason)) }
        let exits = armTermination(process)
        do {
            try process.run()
        } catch {
            disarm(process)
            return .failure(CaptureFailure(reason: describe(error)))
        }
        let handle = pipe.fileHandleForReading
        let reader = Task.detached { handle.readDataToEndOfFile() }
        guard await waitForExit(exits, timeout: timeout) else {
            await terminate(process, exits: exits)
            reader.cancel()
            let seconds = timeout.components.seconds
            return .failure(CaptureFailure(reason: "it didn’t answer within \(seconds) s"))
        }
        await settle(process)
        let data = await reader.value
        let text = String(bytes: data, encoding: .utf8) ?? String(data.map { Character(UnicodeScalar($0)) })
        return .success((process.terminationStatus == 0, text))
    }
}
