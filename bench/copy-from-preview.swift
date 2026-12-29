// What Preview copies for a partial selection, for bench/run-copy-bench.sh --readers (#2323). macOS only.
// Preview selects and copies with PDFKit; this asks PDFKit for the same selection, without a window and
// without the clipboard, and saves the RTF and the plain text that Preview would put there.
//
//   swiftc -O bench/copy-from-preview.swift -o /tmp/copy-from-preview
//   /tmp/copy-from-preview <directory with PDFs> tests/copy-benchmark/selections.tsv <output directory>
//
// Writes <source>.<program>.<selection>.{rtf,txt}. The selection "all" is written too, so that it can be
// compared with a real Cmd+A and Cmd+C (bench/copy_from_readers.py).
import AppKit
import PDFKit

let arguments = CommandLine.arguments
guard arguments.count == 4 else {
    FileHandle.standardError.write(Data("usage: copy-from-preview <pdfs> <selections.tsv> <out>\n".utf8))
    exit(2)
}
let output = URL(fileURLWithPath: arguments[3])
try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
let rows = try String(contentsOfFile: arguments[2], encoding: .utf8).split(separator: "\n")
    .filter { !$0.hasPrefix("#") }.map { $0.components(separatedBy: "\t") }

func save(_ selection: PDFSelection, _ name: String) throws {
    guard let text = selection.string, let rich = selection.attributedString else { return }
    try text.write(to: output.appendingPathComponent(name + ".txt"), atomically: true, encoding: .utf8)
    try rich.rtf(from: NSRange(location: 0, length: rich.length))?.write(to: output.appendingPathComponent(name + ".rtf"))
}

// One entry for each UTF-16 unit that is not a space, with the ligatures taken apart.
struct Unit { let value: UInt16; let page: Int; let index: Int }

func units(_ text: String) -> [UInt16] {
    let folded = text.replacingOccurrences(of: "\u{FB01}", with: "fi").replacingOccurrences(of: "\u{FB02}", with: "fl")
    return Array(folded.filter { !$0.isWhitespace && !"-\u{AD}\u{2010}".contains($0) }.utf16)  // a line end may divide a word
}

func only(_ phrase: String, values: [UInt16]) -> Range<Int>? {
    let wanted = units(phrase)
    var found: Range<Int>?
    for start in 0...max(0, values.count - wanted.count) where values[start...].starts(with: wanted) {
        if found != nil { return nil }
        found = start..<(start + wanted.count)
    }
    return found
}

for file in try FileManager.default.contentsOfDirectory(atPath: arguments[1]).sorted() where file.hasSuffix(".pdf") {
    guard let document = PDFDocument(url: URL(fileURLWithPath: arguments[1]).appendingPathComponent(file)) else { continue }
    let name = String(file.dropLast(4))
    if let all = document.selectionForEntireDocument { try save(all, name + ".all") }

    var letters: [Unit] = []
    for number in 0..<document.pageCount {
        let text = (document.page(at: number)?.string ?? "") as NSString
        for index in 0..<text.length {
            for value in units(text.substring(with: NSRange(location: index, length: 1))) {
                letters.append(Unit(value: value, page: number, index: index))
            }
        }
    }
    let values = letters.map(\.value)
    let whole = String(decoding: values, as: UTF16.self) as NSString
    for row in rows where row.count == 6 && row[0] == name.split(separator: ".")[0] {
        guard let from = only(row[4], values: values), let to = only(row[5], values: values),
              from.lowerBound < to.upperBound else {
            print("left out: \(file), \(row[1]): its ends were not found in order")
            continue
        }
        var start = from.lowerBound
        if row[3] != "-" {  // the drag starts at the item's own number or bullet, where the page has it as text
            let marker = NSRegularExpression.escapedPattern(for: row[3])
            let pattern = row[3] == "•" || row[3].contains(".") ? marker + "$" : "\\(?" + marker + "[.)]$"
            let before = whole.substring(to: start) as NSString
            let match = before.range(of: pattern, options: .regularExpression)
            if match.location != NSNotFound { start = match.location }
        }
        let first = letters[start], last = letters[to.upperBound - 1]
        guard let firstPage = document.page(at: first.page), let lastPage = document.page(at: last.page),
              let selection = document.selection(from: firstPage, atCharacterIndex: first.index, to: lastPage, atCharacterIndex: last.index)
        else { continue }
        try save(selection, name + "." + row[1])
    }
}
