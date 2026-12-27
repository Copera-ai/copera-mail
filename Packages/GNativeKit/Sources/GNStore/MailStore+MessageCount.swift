import Foundation
import GNCore
import GRDB

extension MailStore {
    /// How many message headers of the account are stored locally (Settings: "Downloaded").
    public func messageCount(accountID: AccountID) async throws -> Int {
        try await writer.read { db in
            try Int.fetchOne(db, sql: "SELECT COUNT(*) FROM messages WHERE account_id = ?", arguments: [accountID.rawValue]) ?? 0
        }
    }
}
