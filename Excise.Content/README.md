# Excise.Content

Reading the content of PDF pages: operators, text with its positions, reading order, search in it, and copying it with its formatting.

Most programs refer to `Excise.Core`, which brings this package with it. A page of an open document (`PdfPage`) is an
`IPdfPageContent`, which is what `TextExtractor` and `ContentStreamParser` read.

Its namespaces start with `Excise.Content`. MIT licensed. Part of the
[excise](https://github.com/marctjones/excise) project.
