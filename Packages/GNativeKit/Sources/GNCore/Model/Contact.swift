import Foundation

/// An autocomplete candidate harvested from message headers; higher `score` is better.
public struct ContactSuggestion: Hashable, Sendable {
    public var name: String?
    public var email: String
    public var score: Int64

    public init(name: String?, email: String, score: Int64) {
        self.name = name
        self.email = email
        self.score = score
    }
}
