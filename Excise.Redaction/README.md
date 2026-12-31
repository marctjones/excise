# Excise.Redaction

Removes text, pictures and graphics from a PDF, and hidden content with them, and reports what it could not remove.

What a caller uses is at the top: the redaction of a term or an area, its options and its report, and the check of the
finished copy. So are the types that order the steps. The steps are in folders, which don't refer to each other in a
circle:

| Folder | What it does |
|---|---|
| `Glyphs` | Chooses the letters that go and writes the text operators without them |
| `Fonts` | Takes letters nothing draws any more out of the fonts |
| `Pictures` | Blanks an area of a picture, and the ink of a word in a scan |
| `Drawings` | Lines, shapes, forms and decorations under a redaction |
| `Fields` | Form fields, their appearances, and the XFA form |
| `Carriers` | Other places that repeat the text: properties, bookmarks, comments, tags, links, scripts |
| `AttachedFiles` | Cuts the text out of attachments that are kept |
| `Matching` | Lists matches for a review, and follows the ones a reviewer keeps |
| `Removals` | What a redaction profile removes whole, such as scripts, hidden layers and signatures |
| `CopyCheck` | The steps that clean and check a redacted copy before it is delivered |
| `HiddenContent` | Removes what Hidden Content finds |

Its namespaces start with `Excise.Redaction`. MIT licensed. Part of the
[excise](https://github.com/marctjones/excise) project.
