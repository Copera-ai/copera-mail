import Foundation

extension IMAPConnection {
    // MARK: IDLE

    /// Starts IDLE and returns the stream of unsolicited events (EXISTS, EXPUNGE, FETCH, RECENT). The stream ends after
    /// `stopIdle()`, when `maxDuration` elapses (RFC 2177 asks for a refresh before 29 minutes) or when the connection drops.
    /// While IDLE runs no other command can be sent (they wait until it ends).
    public func idle(maxDuration: Duration = .seconds(25 * 60)) async throws(IMAPError) -> AsyncStream<IMAPEvent> {
        try await admit(exclusive: true)
        let tag = nextTag()
        let (stream, sink) = AsyncStream<IMAPEvent>.makeStream(bufferingPolicy: .unbounded)
        do {
            try await withCheckedThrowingContinuation { (ready: CheckedContinuation<Void, any Error>) in
                if let closedError {
                    exclusiveHeld = false
                    ready.resume(throwing: closedError)
                    return
                }
                var pending = Pending(tag: tag, chunks: [])
                pending.exclusive = true
                pending.isIdle = true
                pending.idleReady = ready
                pending.idleSink = sink
                pending.timeout = timeoutTask(tag: tag)
                idleTag = tag
                register(pending)
                dispatch(tag: tag, chunks: [Array("\(tag) IDLE\r\n".utf8)])
            }
        } catch {
            sink.finish()
            throw Self.map(error)
        }
        inflight[tag]?.timeout?.cancel()
        idleTimer = Task {
            try? await Task.sleep(for: maxDuration)
            guard !Task.isCancelled else { return }
            self.stopIdle(tag: tag)
        }
        sink.onTermination = { [weak self] _ in
            Task { await self?.stopIdle(tag: tag) }
        }
        return stream
    }

    /// IDLE that restarts itself before the server's 29-minute cap: one stream across restarts. It ends after `stopIdle()`,
    /// when the consumer stops iterating, or with the error that closed the connection.
    public func idleEvents(refreshEvery: Duration = .seconds(25 * 60)) -> AsyncThrowingStream<IMAPEvent, any Error> {
        let (stream, sink) = AsyncThrowingStream<IMAPEvent, any Error>.makeStream()
        idleStopRequested = false
        let task = Task {
            do {
                while !idleStopRequested, !Task.isCancelled {
                    let inner = try await idle(maxDuration: refreshEvery)
                    for await event in inner { sink.yield(event) }
                    if let closedError { throw closedError }
                }
                sink.finish()
            } catch {
                sink.finish(throwing: error)
            }
        }
        sink.onTermination = { [weak self] _ in
            task.cancel()
            Task { await self?.stopIdle() }
        }
        return stream
    }

    /// Ends the running IDLE (sends DONE) and stops `idleEvents` from restarting. No-op when no IDLE is running.
    public func stopIdle() {
        idleStopRequested = true
        stopIdle(tag: nil)
    }

    func stopIdle(tag: String?) {
        guard let id = idleTag, var current = inflight[id], current.idleReady == nil, !current.doneSent else { return }
        if let tag, id != tag { return }
        current.doneSent = true
        inflight[id] = current
        idleTimer?.cancel()
        write(Array("DONE\r\n".utf8))
        doneTimer = Task { [commandTimeout] in
            try? await Task.sleep(for: commandTimeout)
            guard !Task.isCancelled else { return }
            self.timedOut(tag: id)
        }
    }
}
