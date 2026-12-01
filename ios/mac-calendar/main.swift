// PhoneBox Calendar: reads the calendars of this Mac (Calendar.app: iCloud, Exchange / Microsoft 365, Google, CalDAV…)
// for the agent's Agenda widget, then quits. It is a small app of its own because macOS only lets an app with a
// calendar usage description ask for calendar access, and the agent is a bare executable.
//
// The agent starts it with `open -W -g -j -n -a PhoneBoxCalendar.app --args --out <file> [--days N] [--ask]` and reads
// the JSON it writes. Without --ask it never shows the permission prompt; it only reports the status.
import AppKit
import EventKit
import Foundation

struct Cal: Encodable { let id: String; let title: String; let account: String; let color: String }
struct Ev: Encodable { let title: String; let start: Int64; let end: Int64; let allDay: Bool; let location: String?; let calendar: String }
struct Out: Encodable { let status: String; let calendars: [Cal]; let events: [Ev]; let error: String? }

var days = 15
var outPath: String?
var ask = false
var args = CommandLine.arguments.dropFirst().makeIterator()
while let a = args.next() {
    switch a {
    case "--days": days = Int(args.next() ?? "") ?? days
    case "--out": outPath = args.next()
    case "--ask": ask = true
    default: break
    }
}
days = max(1, min(60, days))

let store = EKEventStore()

// raw values, so this builds and runs on macOS 13 too: 3 = authorized / fullAccess (macOS 14+), 4 = writeOnly
func statusName() -> String {
    switch EKEventStore.authorizationStatus(for: .event).rawValue {
    case 0: return "notDetermined"
    case 1: return "restricted"
    case 2: return "denied"
    case 3: return "authorized"
    case 4: return "writeOnly"
    default: return "unknown"
    }
}

func requestAccess() {
    let done = DispatchSemaphore(value: 0)
    let finish: (Bool, Error?) -> Void = { _, _ in done.signal() }
    if #available(macOS 14.0, *) {
        store.requestFullAccessToEvents(completion: finish)
    } else {
        store.requestAccess(to: .event, completion: finish)
    }
    // the prompt waits for the person at the Mac; the agent gives up after a few minutes anyway
    _ = done.wait(timeout: .now() + 170)
}

func hex(_ color: NSColor?) -> String {
    guard let c = color?.usingColorSpace(.sRGB) else { return "#60a5fa" }
    let v = { (x: CGFloat) in Int32((max(0, min(1, x)) * 255).rounded()) }
    return String(format: "#%02x%02x%02x", v(c.redComponent), v(c.greenComponent), v(c.blueComponent))
}

func ms(_ d: Date) -> Int64 { Int64((d.timeIntervalSince1970 * 1000).rounded()) }

func read() -> Out {
    if ask && EKEventStore.authorizationStatus(for: .event).rawValue == 0 { requestAccess() }
    let status = statusName()
    guard status == "authorized" else { return Out(status: status, calendars: [], events: [], error: nil) }
    store.refreshSourcesIfNecessary()
    let cals = store.calendars(for: .event)
    let list = cals.map { Cal(id: $0.calendarIdentifier, title: $0.title, account: $0.source?.title ?? "", color: hex($0.color)) }
        .sorted { ($0.account.lowercased(), $0.title.lowercased()) < ($1.account.lowercased(), $1.title.lowercased()) }
    let from = Calendar.current.date(byAdding: .day, value: -1, to: Calendar.current.startOfDay(for: Date()))!
    let to = Calendar.current.date(byAdding: .day, value: days + 1, to: from)!
    var events: [Ev] = []
    if !cals.isEmpty {
        let found = store.events(matching: store.predicateForEvents(withStart: from, end: to, calendars: cals))
        for e in found where e.status != .canceled {
            guard let start = e.startDate, let end = e.endDate, let cal = e.calendar else { continue }
            let loc = e.location?.trimmingCharacters(in: .whitespacesAndNewlines)
            events.append(Ev(title: (e.title?.isEmpty == false ? e.title! : "(no title)"), start: ms(start), end: ms(end),
                             allDay: e.isAllDay, location: loc?.isEmpty == false ? loc : nil, calendar: cal.calendarIdentifier))
        }
    }
    return Out(status: status, calendars: list, events: events, error: nil)
}

func write(_ out: Out) -> Int32 {
    do {
        let data = try JSONEncoder().encode(out)
        if let path = outPath {
            try data.write(to: URL(fileURLWithPath: path), options: .atomic)
        } else {
            FileHandle.standardOutput.write(data)
        }
        return 0
    } catch {
        FileHandle.standardError.write(("PhoneBoxCalendar: " + error.localizedDescription + "\n").data(using: .utf8)!)
        return 1
    }
}

// An app (no Dock icon, no window), so macOS ties the calendar permission to this bundle and can show its prompt.
let app = NSApplication.shared
app.setActivationPolicy(.accessory)
if ask { app.activate(ignoringOtherApps: true) }
DispatchQueue.global(qos: .userInitiated).async {
    let code = write(read())
    exit(code)
}
app.run()
