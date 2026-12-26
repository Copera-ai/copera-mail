import Foundation
import Network
import os

/// The byte pipe under the SMTP session. The real one is implicit TLS over Network.framework; tests plug in a fake.
protocol SMTPTransport: Sendable {
    func start() async throws(SMTPError)
    func send(_ bytes: [UInt8]) async throws(SMTPError)
    /// The next chunk of bytes; an empty array means the peer closed the connection.
    func receive() async throws(SMTPError) -> [UInt8]
    func close() async
}

/// Resumes a continuation at most once, from any queue.
private final class ResumeOnce<Value: Sendable>: Sendable {
    private let state: OSAllocatedUnfairLock<CheckedContinuation<Value, any Error>?>

    init(_ continuation: CheckedContinuation<Value, any Error>) {
        state = OSAllocatedUnfairLock(initialState: continuation)
    }

    func resume(returning value: Value) {
        take()?.resume(returning: value)
    }

    func resume(throwing error: any Error) {
        take()?.resume(throwing: error)
    }

    private func take() -> CheckedContinuation<Value, any Error>? {
        state.withLock { current in
            defer { current = nil }
            return current
        }
    }
}

/// TLS connection (implicit TLS, port 465) through `NWConnection`.
final class NWSMTPTransport: SMTPTransport {
    private let connection: NWConnection
    private let queue = DispatchQueue(label: "dev.christiancuri.gnative.smtp.transport")

    init(host: String, port: UInt16) {
        connection = NWConnection(host: NWEndpoint.Host(host), port: NWEndpoint.Port(rawValue: port) ?? 465, using: .tls)
    }

    func start() async throws(SMTPError) {
        do {
            try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, any Error>) in
                let once = ResumeOnce(continuation)
                connection.stateUpdateHandler = { state in
                    switch state {
                    case .ready: once.resume(returning: ())
                    case let .failed(error): once.resume(throwing: SMTPError.connection("connection failed: \(error)"))
                    case let .waiting(error): once.resume(throwing: SMTPError.connection("network unavailable: \(error)"))
                    case .cancelled: once.resume(throwing: SMTPError.connection("cancelled"))
                    default: break
                    }
                }
                connection.start(queue: queue)
            }
        } catch {
            connection.cancel()
            throw (error as? SMTPError) ?? .connection("\(error)")
        }
    }

    func send(_ bytes: [UInt8]) async throws(SMTPError) {
        do {
            try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, any Error>) in
                let once = ResumeOnce(continuation)
                connection.send(content: Data(bytes), completion: .contentProcessed { error in
                    if let error {
                        once.resume(throwing: SMTPError.connection("send failed: \(error)"))
                    } else {
                        once.resume(returning: ())
                    }
                })
            }
        } catch {
            throw (error as? SMTPError) ?? .connection("\(error)")
        }
    }

    func receive() async throws(SMTPError) -> [UInt8] {
        do {
            return try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<[UInt8], any Error>) in
                let once = ResumeOnce(continuation)
                connection.receive(minimumIncompleteLength: 1, maximumLength: 64 * 1024) { data, _, isComplete, error in
                    if let error {
                        once.resume(throwing: SMTPError.connection("receive failed: \(error)"))
                    } else if let data, !data.isEmpty {
                        once.resume(returning: [UInt8](data))
                    } else if isComplete {
                        once.resume(returning: [])
                    } else {
                        once.resume(throwing: SMTPError.connection("empty read"))
                    }
                }
            }
        } catch {
            throw (error as? SMTPError) ?? .connection("\(error)")
        }
    }

    func close() async {
        connection.cancel()
    }
}
