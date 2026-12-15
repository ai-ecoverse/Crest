import Foundation
import Synchronization

/// How a request through the network bridge treats a redirect, as `fetch`'s
/// `redirect` option names it.
struct BrowserNetworkRedirect: Equatable, Sendable {
    // MARK: - Static Variables

    /// Goes on to where each redirect points.
    static let follow = Self(name: "follow", follows: true, fails: false)
    /// Fails the request at the first redirect.
    static let error = Self(name: "error", follows: false, fails: true)
    /// Answers with the redirect itself: its real status and headers.
    static let manual = Self(name: "manual", follows: false, fails: false)
    private static let all = [follow, error, manual]

    // MARK: - Variables

    let name: String
    /// Whether the request goes on to where a redirect points.
    let follows: Bool
    /// Whether a redirect fails the request instead of answering it.
    let fails: Bool

    // MARK: - Initializers

    private init(name: String, follows: Bool, fails: Bool) {
        self.name = name
        self.follows = follows
        self.fails = fails
    }

    /// The mode `fetch` spells `name`, or nil for one it doesn't know.
    init?(named name: String) {
        guard let mode = Self.all.first(where: { $0.name == name }) else { return nil }
        self = mode
    }
}

/// One request the network bridge makes for a page, and its answer as it
/// arrives: the head once, then the body in the pieces the page reads, so a
/// large or streamed body never waits whole in memory. The session pauses
/// the transfer while the page falls behind.
final class BrowserNetworkExchange: Sendable {
    // MARK: - Types

    /// What a page learns before the body: the status, the headers a page
    /// may read, and where the answer came from.
    struct Head: Sendable {
        let status: Int
        let headers: [[String]]
        let url: String
        let redirected: Bool
    }

    /// Why an exchange gave no answer, in words the page's error carries.
    struct Failure: Error, Equatable, Sendable {
        static let redirected = Self(message: "the request was redirected")
        static let unanswered = Self(message: "the server sent no answer")
        static let busy = Self(message: "the body is already being read")

        let message: String

        init(message: String) {
            self.message = message
        }

        init(_ error: any Error) {
            message = (error as? Self)?.message ?? error.localizedDescription
        }
    }

    private struct State {
        var head: CheckedContinuation<Head, any Error>?
        var isAnswered = false
        var isRedirected = false
        var buffer = Data()
        var reader: CheckedContinuation<Data?, any Error>?
        var isFinished = false
        var failure: Failure?
        var isPaused = false

        /// The next piece of the body.
        mutating func take() -> Data {
            let count = min(buffer.count, BrowserNetworkExchange.chunkBytes)
            let chunk = Data(buffer.prefix(count))
            buffer.removeFirst(count)
            return chunk
        }
    }

    // MARK: - Static Variables

    /// The most one read hands the page.
    static let chunkBytes = 1024 * 1024
    /// How much may wait unread before the transfer pauses, and how little
    /// before it goes on.
    private static let pauseBytes = 4 * 1024 * 1024
    private static let resumeBytes = 1024 * 1024
    /// Headers a page can never read, as `fetch` keeps them from it.
    private static let unexposed: Set<String> = ["set-cookie", "set-cookie2"]
    /// Headers that go only to the origin the page addressed, never to one a
    /// redirect leads to.
    private static let originBound = ["Authorization", "Cookie", "Origin", "Proxy-Authorization", "Referer"]

    // MARK: - Variables

    private let task: URLSessionDataTask
    private let redirect: BrowserNetworkRedirect
    private let state = Mutex(State())

    // MARK: - Initializers

    init(task: URLSessionDataTask, redirect: BrowserNetworkRedirect) {
        self.task = task
        self.redirect = redirect
    }

    // MARK: - Actions - Page

    /// Sends the request and waits for the head of its answer.
    func head() async throws -> Head {
        try await withCheckedThrowingContinuation { continuation in
            state.withLock { $0.head = continuation }
            task.resume()
        }
    }

    /// The next piece of the body, or nil once it ended.
    func read() async throws -> Data? {
        let chunk = try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Data?, any Error>) in
            let ready: Result<Data?, any Error>? = state.withLock { state in
                if !state.buffer.isEmpty { return .success(state.take()) }
                if state.isFinished { return state.failure.map { .failure($0) } ?? .success(nil) }
                guard state.reader == nil else { return .failure(Failure.busy) }
                state.reader = continuation
                return nil
            }
            if let ready { continuation.resume(with: ready) }
        }
        let resumes = state.withLock { state in
            guard state.isPaused, state.buffer.count < Self.resumeBytes else { return false }
            state.isPaused = false
            return true
        }
        if resumes { task.resume() }
        return chunk
    }

    /// Stops the request, and fails whatever waits on it.
    func cancel() {
        task.cancel()
    }

    // MARK: - Actions - Session

    /// The request a redirect leads to, or nil to answer with the redirect.
    func redirecting(_ response: HTTPURLResponse, to request: URLRequest) -> URLRequest? {
        if redirect.fails {
            answer(throwing: .redirected)
            task.cancel()
            return nil
        }
        guard redirect.follows else {
            answer(with: response)
            return nil
        }
        state.withLock { $0.isRedirected = true }
        var next = request
        if response.url?.devToolsOrigin != request.url?.devToolsOrigin {
            for name in Self.originBound { next.setValue(nil, forHTTPHeaderField: name) }
        }
        return next
    }

    func received(_ response: URLResponse) {
        guard let response = response as? HTTPURLResponse else {
            answer(throwing: .unanswered)
            task.cancel()
            return
        }
        answer(with: response)
    }

    func received(_ data: Data) {
        let (reader, chunk, pauses) = state.withLock { state -> (CheckedContinuation<Data?, any Error>?, Data?, Bool) in
            state.buffer.append(data)
            if let reader = state.reader {
                state.reader = nil
                return (reader, state.take(), false)
            }
            guard !state.isPaused, state.buffer.count > Self.pauseBytes else { return (nil, nil, false) }
            state.isPaused = true
            return (nil, nil, true)
        }
        if pauses { task.suspend() }
        reader?.resume(returning: chunk)
    }

    func finished(_ error: (any Error)?) {
        let failure = error.map { Failure($0) }
        let (head, reader, chunk) = state.withLock {
            state -> (CheckedContinuation<Head, any Error>?, CheckedContinuation<Data?, any Error>?, Data?) in
            state.isFinished = true
            state.failure = failure
            let head = state.isAnswered ? nil : state.head
            state.isAnswered = true
            state.head = nil
            let reader = state.reader
            state.reader = nil
            return (head, reader, reader != nil && !state.buffer.isEmpty ? state.take() : nil)
        }
        head?.resume(throwing: failure ?? .unanswered)
        if let reader {
            if let chunk {
                reader.resume(returning: chunk)
            } else if let failure {
                reader.resume(throwing: failure)
            } else {
                reader.resume(returning: nil)
            }
        }
    }

    // MARK: - Mutators

    private func answer(with response: HTTPURLResponse) {
        let headers = response.allHeaderFields.compactMap { key, value -> [String]? in
            guard let name = (key as? String)?.lowercased(), !Self.unexposed.contains(name) else { return nil }
            return [name, "\(value)"]
        }
        let (head, redirected) = state.withLock { state -> (CheckedContinuation<Head, any Error>?, Bool) in
            guard !state.isAnswered else { return (nil, false) }
            state.isAnswered = true
            defer { state.head = nil }
            return (state.head, state.isRedirected)
        }
        head?.resume(
            returning: Head(
                status: response.statusCode, headers: headers.sorted { $0[0] < $1[0] },
                url: response.url?.absoluteString ?? "", redirected: redirected))
    }

    private func answer(throwing failure: Failure) {
        let head = state.withLock { state -> CheckedContinuation<Head, any Error>? in
            guard !state.isAnswered else { return nil }
            state.isAnswered = true
            defer { state.head = nil }
            return state.head
        }
        head?.resume(throwing: failure)
    }
}

/// The session every exchange shares. It is ephemeral and keeps no cookies,
/// credentials or cache, so a request carries nothing of the person's and
/// leaves nothing behind, whichever Space's page asked for it.
final class BrowserNetworkSession: Sendable {
    // MARK: - Types

    /// Hands each task's events to its exchange.
    private final class Delegate: NSObject, URLSessionDataDelegate, Sendable {
        let exchanges = Mutex<[Int: BrowserNetworkExchange]>([:])

        func exchange(for task: URLSessionTask) -> BrowserNetworkExchange? {
            exchanges.withLock { $0[task.taskIdentifier] }
        }

        func urlSession(
            _: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
            newRequest request: URLRequest, completionHandler: @escaping @Sendable (URLRequest?) -> Void
        ) {
            completionHandler(exchange(for: task)?.redirecting(response, to: request))
        }

        func urlSession(
            _: URLSession, dataTask: URLSessionDataTask, didReceive response: URLResponse,
            completionHandler: @escaping @Sendable (URLSession.ResponseDisposition) -> Void
        ) {
            exchange(for: dataTask)?.received(response)
            completionHandler(.allow)
        }

        func urlSession(_: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
            exchange(for: dataTask)?.received(data)
        }

        func urlSession(_: URLSession, task: URLSessionTask, didCompleteWithError error: (any Error)?) {
            let exchange = exchanges.withLock { $0.removeValue(forKey: task.taskIdentifier) }
            exchange?.finished(error)
        }
    }

    // MARK: - Static Variables

    static let shared = BrowserNetworkSession()
    /// How long a request may go without a byte, as a page's own `fetch`
    /// allows a slow model to think.
    private static let idleTimeout: TimeInterval = 300

    // MARK: - Variables

    private let delegate = Delegate()
    private let session: URLSession

    // MARK: - Initializers

    private init() {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.httpCookieAcceptPolicy = .never
        configuration.httpShouldSetCookies = false
        configuration.httpCookieStorage = nil
        configuration.urlCredentialStorage = nil
        configuration.urlCache = nil
        configuration.requestCachePolicy = .reloadIgnoringLocalCacheData
        configuration.timeoutIntervalForRequest = Self.idleTimeout
        session = URLSession(configuration: configuration, delegate: delegate, delegateQueue: nil)
    }

    // MARK: - Actions - Requests

    /// An exchange for `request`, which starts once its head is awaited.
    func exchange(for request: URLRequest, redirect: BrowserNetworkRedirect) -> BrowserNetworkExchange {
        let task = session.dataTask(with: request)
        let exchange = BrowserNetworkExchange(task: task, redirect: redirect)
        delegate.exchanges.withLock { $0[task.taskIdentifier] = exchange }
        return exchange
    }
}
