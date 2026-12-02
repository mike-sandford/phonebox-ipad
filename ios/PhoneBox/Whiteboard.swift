import PencilKit
import UIKit

/// The Whiteboard widget's drawings: one per widget (`<page id>/<widget id>`), kept on the iPad only, in Application
/// Support/Whiteboards as PencilKit data. The panel shows a picture of each (`window.onWhiteboard(id, dataURL)`), and
/// the board itself is a full-screen PencilKit canvas (WhiteboardViewController).
final class WhiteboardStore {
    private let dir: URL

    init() {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        dir = base.appendingPathComponent("Whiteboards", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    }

    /// The file for a widget id: its UTF-8 bytes in hex, so any id is a safe file name and two ids never share one.
    private func file(_ id: String) -> URL {
        let name = Data(id.utf8).prefix(100).map { String(format: "%02x", $0) }.joined()
        return dir.appendingPathComponent(name + ".drawing")
    }

    func load(_ id: String) -> PKDrawing {
        guard let data = try? Data(contentsOf: file(id)), let drawing = try? PKDrawing(data: data) else { return PKDrawing() }
        return drawing
    }

    func save(_ drawing: PKDrawing, id: String) {
        if drawing.strokes.isEmpty {
            try? FileManager.default.removeItem(at: file(id))
        } else {
            try? drawing.dataRepresentation().write(to: file(id), options: .atomic)
        }
    }

    /// A small JPEG of the board for the widget ("" for an empty board), as a data: URL.
    func preview(_ id: String, board: CGSize) -> String {
        let drawing = load(id)
        guard !drawing.strokes.isEmpty, board.width > 0, board.height > 0 else { return "" }
        let image = Self.render(drawing, board: board, scale: min(1, 900 / board.width))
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

/// The full-screen board: draw with the Apple Pencil (PencilKit and its tool picker), then "Save to Notes" hands the
/// drawing to the share sheet, where Notes files it in a new or an existing note (and iCloud brings it to the Mac).
/// An app cannot write into Notes by itself, so the share sheet is the way in. The drawing is saved as it changes.
final class WhiteboardViewController: UIViewController, PKCanvasViewDelegate {
    let boardId: String
    private let boardTitle: String
    private let store: WhiteboardStore
    /// Called after the board closes, so the widget can show the new picture.
    var onClose: (() -> Void)?

    private let canvas = PKCanvasView()
    private let toolPicker = PKToolPicker()
    private let bar = UIStackView()
    private var saveTimer: Timer?

    init(id: String, title: String, store: WhiteboardStore) {
        boardId = id
        boardTitle = title
        self.store = store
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
        canvas.drawingPolicy = .default // the Pencil draws; a finger too unless "Only Draw with Apple Pencil" is on
        canvas.alwaysBounceVertical = false
        canvas.contentInsetAdjustmentBehavior = .never
        canvas.drawing = store.load(boardId)
        canvas.delegate = self
        canvas.frame = view.bounds
        canvas.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        view.addSubview(canvas)

        bar.axis = .horizontal
        bar.spacing = 10
        bar.alignment = .center
        bar.translatesAutoresizingMaskIntoConstraints = false
        bar.addArrangedSubview(button("Done", symbol: "chevron.down") { [weak self] _ in self?.close() })
        let title = UILabel()
        title.text = boardTitle
        title.font = .preferredFont(forTextStyle: .headline)
        title.textColor = .secondaryLabel
        title.setContentHuggingPriority(.defaultLow, for: .horizontal)
        title.textAlignment = .center
        bar.addArrangedSubview(title)
        bar.addArrangedSubview(button(nil, symbol: "arrow.uturn.backward") { [weak self] _ in self?.canvas.undoManager?.undo() })
        bar.addArrangedSubview(button(nil, symbol: "arrow.uturn.forward") { [weak self] _ in self?.canvas.undoManager?.redo() })
        bar.addArrangedSubview(button(nil, symbol: "trash") { [weak self] _ in self?.askClear() })
        bar.addArrangedSubview(button("Save to Notes", symbol: "note.text.badge.plus", prominent: true) { [weak self] action in
            self?.share(from: action.sender as? UIView)
        })
        view.addSubview(bar)
        NSLayoutConstraint.activate([
            bar.topAnchor.constraint(equalTo: view.safeAreaLayoutGuide.topAnchor, constant: 12),
            bar.leadingAnchor.constraint(equalTo: view.safeAreaLayoutGuide.leadingAnchor, constant: 16),
            bar.trailingAnchor.constraint(equalTo: view.safeAreaLayoutGuide.trailingAnchor, constant: -16),
        ])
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

    private func button(_ title: String?, symbol: String, prominent: Bool = false,
                        _ handler: @escaping UIActionHandler) -> UIButton {
        var config: UIButton.Configuration = prominent ? .filled() : .gray()
        config.title = title
        config.image = UIImage(systemName: symbol)
        config.imagePadding = 6
        config.cornerStyle = .large
        config.buttonSize = .large
        let b = UIButton(configuration: config, primaryAction: UIAction(handler: handler))
        b.setContentHuggingPriority(.required, for: .horizontal)
        if title == nil {
            b.accessibilityLabel = symbol == "trash" ? "Clear" : symbol.contains("backward") ? "Undo" : "Redo"
        }
        return b
    }

    // MARK: - drawing

    func canvasViewDrawingDidChange(_ canvasView: PKCanvasView) {
        // saved a moment after the last stroke, and always when the board closes
        saveTimer?.invalidate()
        saveTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.saveNow() }
        }
    }

    private func saveNow() {
        saveTimer?.invalidate()
        saveTimer = nil
        store.save(canvas.drawing, id: boardId)
    }

    func close() {
        saveNow()
        toolPicker.setVisible(false, forFirstResponder: canvas)
        canvas.resignFirstResponder()
        let done = onClose
        // from the panel, so a share sheet or an alert still open on the board closes with it
        (presentingViewController ?? self).dismiss(animated: true) { done?() }
    }

    private func askClear() {
        guard !canvas.drawing.strokes.isEmpty else { return }
        let ask = UIAlertController(title: "Clear the board?", message: "Undo brings it back until the board closes.",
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
        guard !canvas.drawing.strokes.isEmpty else {
            let a = UIAlertController(title: "The board is empty", message: "Draw something first.", preferredStyle: .alert)
            a.addAction(UIAlertAction(title: "OK", style: .default))
            present(a, animated: true)
            return
        }
        saveNow()
        let image = WhiteboardStore.render(canvas.drawing, board: canvas.bounds.size,
                                           scale: view.window?.screen.scale ?? 2)
        let stamp = DateFormatter.localizedString(from: Date(), dateStyle: .medium, timeStyle: .short)
        // the text becomes the note's first line (its title in Notes), the picture follows it
        let sheet = UIActivityViewController(activityItems: ["\(boardTitle) · \(stamp)", image], applicationActivities: nil)
        sheet.popoverPresentationController?.sourceView = source ?? view
        if source == nil { sheet.popoverPresentationController?.sourceRect = CGRect(x: view.bounds.midX, y: 60, width: 0, height: 0) }
        sheet.completionWithItemsHandler = { [weak self] type, completed, _, _ in
            guard completed, let self else { return }
            let toNotes = type?.rawValue.contains("mobilenotes") == true
            self.offerFreshBoard(toNotes ? "Saved to Notes" : "Sent")
        }
        present(sheet, animated: true)
    }

    private func offerFreshBoard(_ title: String) {
        let ask = UIAlertController(title: title, message: "Start a clean board for the next one?", preferredStyle: .alert)
        ask.addAction(UIAlertAction(title: "Keep drawing", style: .cancel))
        ask.addAction(UIAlertAction(title: "Clear the board", style: .destructive) { [weak self] _ in self?.clear() })
        present(ask, animated: true)
    }
}
