import PencilKit
import UIKit
import UIKit.UIGestureRecognizerSubclass

/// The Whiteboard widget's boards, kept on the iPad only, in Application Support/Whiteboards:
/// `boards/<uuid>.drawing` (PencilKit data) and `boards/<uuid>.json` (typed notes, dates), plus `widgets.json`, which
/// board each widget (`<page id>/<widget id>`) shows now. Every board stays until it is deleted from the Boards list, so
/// a board saved to Notes can be opened again later. The panel shows a picture of each widget's board
/// (`window.onWhiteboard(id, dataURL)`); the board itself is WhiteboardViewController.
final class WhiteboardStore {
    struct Meta: Codable {
        var notes = ""
        var created = Date()
        var modified = Date()
        var sentToNotes: Date?
    }

    struct Board {
        let id: String
        let meta: Meta
        /// The first line of the typed notes, else the date it was started.
        var name: String {
            let first = meta.notes.split(whereSeparator: \.isNewline).first.map(String.init)?.trimmingCharacters(in: .whitespaces) ?? ""
            return first.isEmpty ? "Board of " + DateFormatter.localizedString(from: meta.created, dateStyle: .medium, timeStyle: .short) : first
        }
    }

    private let dir: URL
    private let boardsDir: URL
    private var widgets: [String: String]

    init() {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        dir = base.appendingPathComponent("Whiteboards", isDirectory: true)
        boardsDir = dir.appendingPathComponent("boards", isDirectory: true)
        try? FileManager.default.createDirectory(at: boardsDir, withIntermediateDirectories: true)
        widgets = (try? JSONDecoder().decode([String: String].self, from: Data(contentsOf: dir.appendingPathComponent("widgets.json")))) ?? [:]
    }

    private func drawingFile(_ board: String) -> URL { boardsDir.appendingPathComponent(board + ".drawing") }
    private func metaFile(_ board: String) -> URL { boardsDir.appendingPathComponent(board + ".json") }
    private static func valid(_ board: String) -> Bool { UUID(uuidString: board) != nil }

    // MARK: which board a widget shows

    /// The widget's board, a new empty one the first time.
    func current(for widget: String) -> String {
        if let board = widgets[widget], Self.valid(board) { return board }
        let board = UUID().uuidString
        setCurrent(board, for: widget)
        return board
    }

    func setCurrent(_ board: String, for widget: String) {
        widgets[widget] = board
        if let data = try? JSONEncoder().encode(widgets) {
            try? data.write(to: dir.appendingPathComponent("widgets.json"), options: .atomic)
        }
    }

    // MARK: boards

    func drawing(_ board: String) -> PKDrawing {
        guard let data = try? Data(contentsOf: drawingFile(board)), let drawing = try? PKDrawing(data: data) else { return PKDrawing() }
        return drawing
    }

    func meta(_ board: String) -> Meta {
        (try? JSONDecoder().decode(Meta.self, from: Data(contentsOf: metaFile(board)))) ?? Meta()
    }

    /// Saves a board. An empty board (no strokes, no notes) is not kept, so it never clutters the Boards list.
    func save(_ board: String, drawing: PKDrawing, notes: String, sentToNotes: Bool = false) {
        guard Self.valid(board) else { return }
        if drawing.strokes.isEmpty && notes.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            delete(board)
            return
        }
        var meta = (try? JSONDecoder().decode(Meta.self, from: Data(contentsOf: metaFile(board)))) ?? Meta()
        meta.notes = notes
        meta.modified = Date()
        if sentToNotes { meta.sentToNotes = Date() }
        try? drawing.dataRepresentation().write(to: drawingFile(board), options: .atomic)
        if let data = try? JSONEncoder().encode(meta) { try? data.write(to: metaFile(board), options: .atomic) }
    }

    func delete(_ board: String) {
        guard Self.valid(board) else { return }
        try? FileManager.default.removeItem(at: drawingFile(board))
        try? FileManager.default.removeItem(at: metaFile(board))
    }

    /// Every kept board, the most recently changed first.
    func all() -> [Board] {
        let names = (try? FileManager.default.contentsOfDirectory(atPath: boardsDir.path)) ?? []
        return names.filter { $0.hasSuffix(".json") }
            .map { String($0.dropLast(5)) }
            .filter(Self.valid)
            .map { Board(id: $0, meta: meta($0)) }
            .sorted { $0.meta.modified > $1.meta.modified }
    }

    // MARK: pictures

    /// A small JPEG of the widget's board for the panel ("" for an empty board), as a data: URL.
    func preview(widget: String, board size: CGSize) -> String {
        let drawing = drawing(current(for: widget))
        guard !drawing.strokes.isEmpty, size.width > 0, size.height > 0 else { return "" }
        let image = Self.render(drawing, board: size, scale: min(1, 900 / size.width))
        guard let jpeg = image.jpegData(compressionQuality: 0.8) else { return "" }
        return "data:image/jpeg;base64," + jpeg.base64EncodedString()
    }

    /// The board as a picture: dark ink on white paper, whatever the iPad's appearance (PencilKit would otherwise
    /// render black ink as white in Dark Mode).
    static func render(_ drawing: PKDrawing, board: CGSize, scale: CGFloat) -> UIImage {
        let rect = CGRect(origin: .zero, size: board)
        var ink = UIImage()
        UITraitCollection(userInterfaceStyle: .light).performAsCurrent {
            ink = drawing.image(from: rect, scale: scale)
        }
        let format = UIGraphicsImageRendererFormat()
        format.scale = scale
        format.opaque = true
        return UIGraphicsImageRenderer(size: board, format: format).image { ctx in
            UIColor.white.setFill()
            ctx.fill(rect)
            ink.draw(in: rect)
        }
    }
}

/// Notices the Apple Pencil touching the board without taking the touch: once a Pencil has been used, a finger no
/// longer draws (it would leave marks from a resting hand). Until then, or when no Pencil has been used for two weeks
/// (unpaired, lost, flat), a finger draws.
private final class PencilSpotter: UIGestureRecognizer {
    var onPencil: (() -> Void)?

    override init(target: Any?, action: Selector?) {
        super.init(target: target, action: action)
        cancelsTouchesInView = false
        delaysTouchesBegan = false
        delaysTouchesEnded = false
    }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent) {
        if touches.contains(where: { $0.type == .pencil }) { onPencil?() }
        state = .failed
    }

    override func canPrevent(_ preventedGestureRecognizer: UIGestureRecognizer) -> Bool { false }
    override func canBePrevented(by preventingGestureRecognizer: UIGestureRecognizer) -> Bool { false }
}

/// The full-screen board: draw with the Apple Pencil (or a finger until a Pencil is used), type notes beside the
/// drawing, then "Save to Notes" hands both to the share sheet, where Notes files them in a new or an existing note
/// (and iCloud brings it to the Mac). An app cannot write into Notes by itself, so the share sheet is the way in.
/// The board is saved as it changes and kept after a save; "Boards" opens any earlier one, "New" starts a clean one.
final class WhiteboardViewController: UIViewController, PKCanvasViewDelegate, UITextViewDelegate {
    private let widgetId: String
    private let widgetTitle: String
    private let store: WhiteboardStore
    private var boardId: String
    /// Called after the board closes, so the widget can show the new picture.
    var onClose: (() -> Void)?

    private let canvas = PKCanvasView()
    private let toolPicker = PKToolPicker()
    private let bar = UIStackView()
    private let titleLabel = UILabel()
    private let notesCard = UIView()
    private let notes = UITextView()
    private let notesHint = UILabel()
    private var keyboardButton: UIButton!
    private var saveTimer: Timer?

    private static let pencilSeenKey = "whiteboard.pencilSeen"
    private static let pencilFor: TimeInterval = 14 * 24 * 3600

    init(widget: String, title: String, store: WhiteboardStore) {
        widgetId = widget
        widgetTitle = title
        self.store = store
        boardId = store.current(for: widget)
        super.init(nibName: nil, bundle: nil)
        modalPresentationStyle = .fullScreen
        overrideUserInterfaceStyle = .light // a whiteboard: white paper, dark ink
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override var prefersStatusBarHidden: Bool { true }
    override var prefersHomeIndicatorAutoHidden: Bool { true }
    // keeps the panel's orientation lock (a full-screen board would otherwise turn with the iPad)
    override var supportedInterfaceOrientations: UIInterfaceOrientationMask {
        presentingViewController?.supportedInterfaceOrientations ?? .landscape
    }

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = .white

        canvas.backgroundColor = .white
        canvas.isOpaque = true
        canvas.alwaysBounceVertical = false
        canvas.contentInsetAdjustmentBehavior = .never
        canvas.delegate = self
        canvas.frame = view.bounds
        canvas.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        view.addSubview(canvas)
        applyDrawingPolicy()
        let spotter = PencilSpotter(target: nil, action: nil)
        spotter.onPencil = { [weak self] in
            UserDefaults.standard.set(Date(), forKey: Self.pencilSeenKey)
            self?.applyDrawingPolicy()
        }
        canvas.addGestureRecognizer(spotter)

        bar.axis = .horizontal
        bar.spacing = 10
        bar.alignment = .center
        bar.translatesAutoresizingMaskIntoConstraints = false
        bar.addArrangedSubview(button("Done", symbol: "chevron.down", label: "Done") { [weak self] _ in self?.close() })
        bar.addArrangedSubview(button("Boards", symbol: "square.grid.2x2", label: "Open a saved whiteboard") { [weak self] action in
            self?.showBoards(from: action.sender as? UIView)
        })
        bar.addArrangedSubview(button(nil, symbol: "square.and.pencil", label: "New board") { [weak self] _ in self?.newBoard() })
        titleLabel.font = .preferredFont(forTextStyle: .headline)
        titleLabel.textColor = .secondaryLabel
        titleLabel.setContentHuggingPriority(.defaultLow, for: .horizontal)
        titleLabel.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        titleLabel.textAlignment = .center
        bar.addArrangedSubview(titleLabel)
        keyboardButton = button(nil, symbol: "keyboard", label: "Type notes") { [weak self] _ in self?.toggleKeyboard() }
        bar.addArrangedSubview(keyboardButton)
        bar.addArrangedSubview(button(nil, symbol: "arrow.uturn.backward", label: "Undo") { [weak self] _ in self?.undoManagerForBoard?.undo() })
        bar.addArrangedSubview(button(nil, symbol: "arrow.uturn.forward", label: "Redo") { [weak self] _ in self?.undoManagerForBoard?.redo() })
        bar.addArrangedSubview(button(nil, symbol: "trash", label: "Clear") { [weak self] _ in self?.askClear() })
        bar.addArrangedSubview(button("Save to Notes", symbol: "note.text.badge.plus", label: "Save to Notes", prominent: true) { [weak self] action in
            self?.share(from: action.sender as? UIView)
        })
        view.addSubview(bar)

        // typed notes: a card on the right, above the keyboard while it is open
        notesCard.backgroundColor = UIColor(white: 0.97, alpha: 0.97)
        notesCard.layer.cornerRadius = 16
        notesCard.layer.borderColor = UIColor(white: 0.85, alpha: 1).cgColor
        notesCard.layer.borderWidth = 1
        notesCard.translatesAutoresizingMaskIntoConstraints = false
        notesCard.isHidden = true
        notes.backgroundColor = .clear
        notes.font = .preferredFont(forTextStyle: .body)
        notes.textColor = .label
        notes.delegate = self
        notes.translatesAutoresizingMaskIntoConstraints = false
        notes.textContainerInset = UIEdgeInsets(top: 12, left: 10, bottom: 12, right: 10)
        notesHint.text = "Notes (go into the note with the drawing)"
        notesHint.font = .preferredFont(forTextStyle: .subheadline)
        notesHint.textColor = .tertiaryLabel
        notesHint.translatesAutoresizingMaskIntoConstraints = false
        notesCard.addSubview(notes)
        notesCard.addSubview(notesHint)
        view.addSubview(notesCard)
        let keyboardTop = notesCard.bottomAnchor.constraint(lessThanOrEqualTo: view.keyboardLayoutGuide.topAnchor, constant: -12)
        let bottom = notesCard.bottomAnchor.constraint(equalTo: view.safeAreaLayoutGuide.bottomAnchor, constant: -110)
        bottom.priority = .defaultHigh // under the tool picker when the keyboard is closed
        NSLayoutConstraint.activate([
            bar.topAnchor.constraint(equalTo: view.safeAreaLayoutGuide.topAnchor, constant: 12),
            bar.leadingAnchor.constraint(equalTo: view.safeAreaLayoutGuide.leadingAnchor, constant: 16),
            bar.trailingAnchor.constraint(equalTo: view.safeAreaLayoutGuide.trailingAnchor, constant: -16),
            notesCard.topAnchor.constraint(equalTo: bar.bottomAnchor, constant: 12),
            notesCard.trailingAnchor.constraint(equalTo: view.safeAreaLayoutGuide.trailingAnchor, constant: -16),
            notesCard.widthAnchor.constraint(equalToConstant: 340),
            keyboardTop, bottom,
            notes.topAnchor.constraint(equalTo: notesCard.topAnchor),
            notes.leadingAnchor.constraint(equalTo: notesCard.leadingAnchor),
            notes.trailingAnchor.constraint(equalTo: notesCard.trailingAnchor),
            notes.bottomAnchor.constraint(equalTo: notesCard.bottomAnchor),
            notesHint.topAnchor.constraint(equalTo: notesCard.topAnchor, constant: 12),
            notesHint.leadingAnchor.constraint(equalTo: notesCard.leadingAnchor, constant: 15),
            notesHint.trailingAnchor.constraint(lessThanOrEqualTo: notesCard.trailingAnchor, constant: -12),
        ])

        loadBoard()
    }

    override func viewDidAppear(_ animated: Bool) {
        super.viewDidAppear(animated)
        toolPicker.addObserver(canvas)
        toolPicker.setVisible(true, forFirstResponder: canvas)
        canvas.becomeFirstResponder()
    }

    override func viewWillDisappear(_ animated: Bool) {
        super.viewWillDisappear(animated)
        saveNow()
    }

    private func button(_ title: String?, symbol: String, label: String, prominent: Bool = false,
                        _ handler: @escaping UIActionHandler) -> UIButton {
        var config: UIButton.Configuration = prominent ? .filled() : .gray()
        config.title = title
        config.image = UIImage(systemName: symbol)
        config.imagePadding = 6
        config.cornerStyle = .large
        config.buttonSize = .large
        let b = UIButton(configuration: config, primaryAction: UIAction(handler: handler))
        b.setContentHuggingPriority(.required, for: .horizontal)
        b.setContentCompressionResistancePriority(.required, for: .horizontal)
        b.accessibilityLabel = label
        return b
    }

    /// A finger draws until a Pencil has been used in the last two weeks, or when iPadOS is set to draw with the
    /// Pencil only.
    private func applyDrawingPolicy() {
        let seen = UserDefaults.standard.object(forKey: Self.pencilSeenKey) as? Date
        let pencilLately = seen.map { Date().timeIntervalSince($0) < Self.pencilFor } ?? false
        canvas.drawingPolicy = (pencilLately || UIPencilInteraction.prefersPencilOnlyDrawing) ? .pencilOnly : .anyInput
    }

    private var undoManagerForBoard: UndoManager? { notes.isFirstResponder ? notes.undoManager : canvas.undoManager }

    // MARK: - boards

    private func loadBoard() {
        canvas.drawing = store.drawing(boardId)
        notes.text = store.meta(boardId).notes
        canvas.undoManager?.removeAllActions()
        updateTitle()
        updateNotesCard()
    }

    private func updateTitle() {
        let meta = store.meta(boardId)
        var text = widgetTitle
        if let sent = meta.sentToNotes {
            text += " · saved to Notes " + DateFormatter.localizedString(from: sent, dateStyle: .short, timeStyle: .short)
        }
        titleLabel.text = text
    }

    private func switchTo(_ board: String) {
        saveNow()
        boardId = board
        store.setCurrent(board, for: widgetId)
        loadBoard()
    }

    private func newBoard() {
        guard !canvas.drawing.strokes.isEmpty || !notes.text.isEmpty else { return } // already a clean board
        switchTo(UUID().uuidString)
    }

    private func showBoards(from source: UIView?) {
        saveNow()
        let list = WhiteboardListViewController(store: store, current: boardId, board: canvas.bounds.size) { [weak self] picked in
            guard let self else { return }
            self.dismiss(animated: true)
            if let picked, picked != self.boardId { self.switchTo(picked) }
        } onDelete: { [weak self] deleted in
            guard let self, deleted == self.boardId else { return }
            self.boardId = UUID().uuidString // the board on screen went: start a clean one
            self.store.setCurrent(self.boardId, for: self.widgetId)
            self.loadBoard()
        }
        list.modalPresentationStyle = .popover
        list.preferredContentSize = CGSize(width: 420, height: 560)
        list.popoverPresentationController?.sourceView = source ?? view
        present(list, animated: true)
    }

    // MARK: - drawing and notes

    func canvasViewDrawingDidChange(_ canvasView: PKCanvasView) { saveSoon() }

    func textViewDidChange(_ textView: UITextView) {
        notesHint.isHidden = !textView.text.isEmpty
        saveSoon()
    }

    func textViewDidBeginEditing(_ textView: UITextView) { updateNotesCard() }

    func textViewDidEndEditing(_ textView: UITextView) {
        updateNotesCard()
        canvas.becomeFirstResponder() // brings the tool picker back
    }

    private func toggleKeyboard() {
        if notes.isFirstResponder {
            notes.resignFirstResponder()
        } else {
            notesCard.isHidden = false
            notes.becomeFirstResponder()
        }
    }

    /// The notes card shows while typing, and whenever the board has notes.
    private func updateNotesCard() {
        notesCard.isHidden = !notes.isFirstResponder && notes.text.isEmpty
        notesHint.isHidden = !notes.text.isEmpty
        var config = keyboardButton.configuration
        config?.image = UIImage(systemName: notes.isFirstResponder ? "keyboard.chevron.compact.down" : "keyboard")
        keyboardButton.configuration = config
        keyboardButton.accessibilityLabel = notes.isFirstResponder ? "Close the keyboard" : "Type notes"
    }

    private func saveSoon() {
        // saved a moment after the last change, and always when the board closes or another opens
        saveTimer?.invalidate()
        saveTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.saveNow() }
        }
    }

    private func saveNow(sentToNotes: Bool = false) {
        saveTimer?.invalidate()
        saveTimer = nil
        store.save(boardId, drawing: canvas.drawing, notes: notes.text, sentToNotes: sentToNotes)
    }

    func close() {
        notes.resignFirstResponder()
        saveNow()
        toolPicker.setVisible(false, forFirstResponder: canvas)
        canvas.resignFirstResponder()
        let done = onClose
        // from the panel, so a share sheet, list or alert still open on the board closes with it
        (presentingViewController ?? self).dismiss(animated: true) { done?() }
    }

    private func askClear() {
        guard !canvas.drawing.strokes.isEmpty else { return }
        let ask = UIAlertController(title: "Clear the drawing?", message: "Your typed notes stay. Undo brings the drawing back.",
                                    preferredStyle: .alert)
        ask.addAction(UIAlertAction(title: "Cancel", style: .cancel))
        ask.addAction(UIAlertAction(title: "Clear", style: .destructive) { [weak self] _ in self?.clear() })
        present(ask, animated: true)
    }

    private func clear() {
        // through the undo manager, so Undo brings the strokes back
        let before = canvas.drawing
        canvas.undoManager?.registerUndo(withTarget: canvas) { $0.drawing = before }
        canvas.drawing = PKDrawing()
    }

    // MARK: - Notes

    private func share(from source: UIView?) {
        let typed = notes.text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !canvas.drawing.strokes.isEmpty || !typed.isEmpty else {
            let a = UIAlertController(title: "The board is empty", message: "Draw or type something first.", preferredStyle: .alert)
            a.addAction(UIAlertAction(title: "OK", style: .default))
            present(a, animated: true)
            return
        }
        notes.resignFirstResponder()
        saveNow()
        let stamp = DateFormatter.localizedString(from: Date(), dateStyle: .medium, timeStyle: .short)
        // the first line becomes the note's title in Notes; the typed notes follow, then the picture
        var text = "\(widgetTitle) · \(stamp)"
        if !typed.isEmpty { text += "\n\n" + typed }
        var items: [Any] = [text]
        if !canvas.drawing.strokes.isEmpty {
            items.append(WhiteboardStore.render(canvas.drawing, board: canvas.bounds.size, scale: view.window?.screen.scale ?? 2))
        }
        let sheet = UIActivityViewController(activityItems: items, applicationActivities: nil)
        sheet.popoverPresentationController?.sourceView = source ?? view
        if source == nil { sheet.popoverPresentationController?.sourceRect = CGRect(x: view.bounds.midX, y: 60, width: 0, height: 0) }
        sheet.completionWithItemsHandler = { [weak self] type, completed, _, _ in
            guard completed, let self, type?.rawValue.contains("mobilenotes") == true else { return }
            // the board stays as it is; it only remembers when it went to Notes
            self.saveNow(sentToNotes: true)
            self.updateTitle()
        }
        present(sheet, animated: true)
    }
}

/// "Boards": every kept whiteboard with a picture, its name (the first line of its notes, else its date) and when it
/// last changed. A tap opens it; swipe to delete.
private final class WhiteboardListViewController: UITableViewController {
    private let store: WhiteboardStore
    private let currentId: String
    private let boardSize: CGSize
    private var boards: [WhiteboardStore.Board] = []
    private var pictures: [String: UIImage] = [:]
    private let onPick: (String?) -> Void
    private let onDelete: (String) -> Void

    init(store: WhiteboardStore, current: String, board: CGSize,
         onPick: @escaping (String?) -> Void, onDelete: @escaping (String) -> Void) {
        self.store = store
        currentId = current
        boardSize = board
        self.onPick = onPick
        self.onDelete = onDelete
        super.init(style: .insetGrouped)
        overrideUserInterfaceStyle = .light
    }

    required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

    override func viewDidLoad() {
        super.viewDidLoad()
        title = "Whiteboards"
        tableView.rowHeight = 84
        boards = store.all()
        if boards.isEmpty {
            let empty = UILabel()
            empty.text = "No saved whiteboards yet."
            empty.textColor = .secondaryLabel
            empty.textAlignment = .center
            tableView.backgroundView = empty
        }
    }

    override func tableView(_ tableView: UITableView, numberOfRowsInSection section: Int) -> Int { boards.count }

    override func tableView(_ tableView: UITableView, cellForRowAt indexPath: IndexPath) -> UITableViewCell {
        let board = boards[indexPath.row]
        let cell = UITableViewCell(style: .subtitle, reuseIdentifier: nil)
        var content = cell.defaultContentConfiguration()
        content.text = board.name
        var detail = DateFormatter.localizedString(from: board.meta.modified, dateStyle: .medium, timeStyle: .short)
        if board.meta.sentToNotes != nil { detail += " · in Notes" }
        if board.id == currentId { detail += " · open now" }
        content.secondaryText = detail
        content.image = picture(board.id)
        content.imageProperties.maximumSize = CGSize(width: 88, height: 66)
        content.imageProperties.cornerRadius = 6
        cell.contentConfiguration = content
        cell.accessoryType = board.id == currentId ? .checkmark : .none
        return cell
    }

    private func picture(_ board: String) -> UIImage {
        if let p = pictures[board] { return p }
        let p = WhiteboardStore.render(store.drawing(board), board: boardSize, scale: 88 / max(boardSize.width, 1) * 2)
        pictures[board] = p
        return p
    }

    override func tableView(_ tableView: UITableView, didSelectRowAt indexPath: IndexPath) {
        onPick(boards[indexPath.row].id)
    }

    override func tableView(_ tableView: UITableView, commit editingStyle: UITableViewCell.EditingStyle, forRowAt indexPath: IndexPath) {
        guard editingStyle == .delete else { return }
        let board = boards.remove(at: indexPath.row)
        store.delete(board.id)
        tableView.deleteRows(at: [indexPath], with: .automatic)
        onDelete(board.id)
    }
}
