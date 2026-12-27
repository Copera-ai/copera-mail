import GNCore
import GNDesign
import SwiftUI

/// SW-91: the list header while two or more conversations are selected. It replaces the title row: "N selected", a select-all
/// checkbox and labeled actions that apply to the whole selection (with the usual undo toast), then clear it.
struct BulkSelectionBar: View {
    let model: MainWindowModel
    @State private var showLabels = false
    @State private var showMove = false

    private var count: Int { model.selection.selected.count }
    private var firstRow: ThreadRow? { model.selection.rows.first { model.selection.selected.contains($0.key) } }

    var body: some View {
        VStack(spacing: 4) {
            HStack(spacing: 10) {
                Button { toggleAll() } label: {
                    Image(systemName: model.selection.isAllSelected ? "checkmark.square.fill" : "minus.square.fill")
                        .font(.system(size: 17))
                        .foregroundStyle(GNToken.text.color)
                        .frame(width: 26, height: 26)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help(model.selection.isAllSelected ? "Clear selection" : "Select all loaded conversations")
                .accessibilityLabel("Select all")
                Text("\(count) selected").font(GNFont.title).foregroundStyle(GNToken.text.color).lineLimit(1)
                Spacer(minLength: 8)
                Button("Cancel") { model.cancelSelection() }
                    .buttonStyle(GNSecondaryButtonStyle())
                    .help("Clear the selection (Esc)")
            }
            .frame(height: 38)
            HStack(spacing: 2) {
                let read = model.bulkReadActions
                if read.canMarkRead { BulkActionButton("envelope.open", "Mark as read") { model.performBulk(.markRead) } }
                if read.canMarkUnread { BulkActionButton("envelope.badge", "Mark as unread") { model.performBulk(.markUnread) } }
                BulkActionButton("archivebox", "Archive") { model.performBulk(.archive) }
                BulkActionButton("trash", "Move to Trash") { model.performBulk(.trash) }
                BulkActionButton("tag", "Label…") { showLabels = true }
                    .popover(isPresented: $showLabels, arrowEdge: .bottom) { labelsPopover }
                BulkActionButton("folder", "Move to…") { showMove = true }
                    .popover(isPresented: $showMove, arrowEdge: .bottom) { movePopover }
            }
            .frame(height: 50)
        }
        .padding(.horizontal, 12)
        .padding(.bottom, 4)
        .frame(maxWidth: .infinity)
        .overlay(alignment: .bottom) { Rectangle().fill(GNToken.border.color).frame(height: 1) }
    }

    private func toggleAll() {
        if model.selection.isAllSelected { model.selection.clearSelection() } else { model.selection.selectAll() }
    }

    private var subject: String { "\(count) conversations" }

    private var labelsPopover: some View {
        LabelsPopover(
            subject: subject,
            account: firstRow.flatMap { model.account($0.key.accountID) },
            tint: firstRow.map { model.tintFor($0.key.accountID) },
            labels: firstRow.flatMap { model.labels[$0.key.accountID] } ?? []
        )
    }

    private var movePopover: some View {
        MovePopover(
            subject: subject,
            account: firstRow.flatMap { model.account($0.key.accountID) },
            tint: firstRow.map { model.tintFor($0.key.accountID) },
            labels: firstRow.flatMap { model.labels[$0.key.accountID] } ?? [],
            onMove: { action in
                showMove = false
                model.performBulk(action)
            }
        )
    }
}

/// An icon over a short caption, one of the bar's actions.
struct BulkActionButton: View {
    let symbol: String
    let title: String
    let action: () -> Void
    @State private var isHovering = false

    init(_ symbol: String, _ title: String, action: @escaping () -> Void) {
        self.symbol = symbol
        self.title = title
        self.action = action
    }

    var body: some View {
        Button(action: action) {
            VStack(spacing: 3) {
                Image(systemName: symbol).font(.system(size: 15))
                Text(title).font(GNFont.hint).lineLimit(1).minimumScaleFactor(0.75)
            }
            .foregroundStyle(isHovering ? GNToken.text.color : GNToken.text2.color)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(isHovering ? GNToken.bgHover.color : .clear, in: RoundedRectangle(cornerRadius: GNRadius.control, style: .continuous))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovering = $0 }
        .accessibilityLabel(title)
    }
}

/// SW-91: the reader pane while several conversations are selected: the same actions as large buttons.
struct BulkSelectionPane: View {
    let model: MainWindowModel

    var body: some View {
        VStack(spacing: 22) {
            VStack(spacing: 6) {
                Text("\(model.selection.selected.count) Conversations Selected").font(GNFont.title).foregroundStyle(GNToken.text.color)
                Text("Choose what to do with all of them.").font(GNFont.control).foregroundStyle(GNToken.text2.color)
            }
            Grid(horizontalSpacing: 12, verticalSpacing: 12) {
                GridRow {
                    BulkPaneButton("archivebox", "Archive") { model.performBulk(.archive) }
                    BulkPaneButton("trash", "Move to Trash") { model.performBulk(.trash) }
                }
                GridRow {
                    BulkPaneButton("envelope.open", "Mark as read") { model.performBulk(.markRead) }
                    BulkPaneButton("envelope.badge", "Mark as unread") { model.performBulk(.markUnread) }
                }
            }
            Text("Press Esc to clear the selection").font(GNFont.hint).foregroundStyle(GNToken.text3.color)
        }
        .padding(40)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(GNToken.bgSurface.color)
    }
}

private struct BulkPaneButton: View {
    let symbol: String
    let title: String
    let action: () -> Void
    @State private var isHovering = false

    init(_ symbol: String, _ title: String, action: @escaping () -> Void) {
        self.symbol = symbol
        self.title = title
        self.action = action
    }

    var body: some View {
        Button(action: action) {
            HStack(spacing: 10) {
                Image(systemName: symbol).font(.system(size: 18))
                Text(title).font(GNFont.title)
            }
            .foregroundStyle(GNToken.text.color)
            .frame(width: 190, height: 64)
            .background(isHovering ? GNToken.bgHover.color : GNToken.bgRaised.color, in: RoundedRectangle(cornerRadius: GNRadius.card, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: GNRadius.card, style: .continuous).strokeBorder(GNToken.border.color))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovering = $0 }
        .accessibilityLabel(title)
    }
}

#if DEBUG
private struct BulkPreview: View {
    let model = MainWindowModel.fixture(.normal)

    var body: some View {
        HStack(spacing: 0) {
            BulkSelectionBar(model: model).frame(width: 440).frame(maxHeight: .infinity, alignment: .top)
            BulkSelectionPane(model: model)
        }
        .frame(width: 1000, height: 320)
        .task {
            await model.loadAll()
            model.selection.selectAll()
        }
    }
}

#Preview("Bulk selection · dark") { BulkPreview().preferredColorScheme(.dark) }
#Preview("Bulk selection · light") { BulkPreview().preferredColorScheme(.light) }
#endif
