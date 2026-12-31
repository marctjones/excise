# Speed and memory by version

Numbers from one machine compare only with each other. The Mac's own records are listed at the end.

## 3.58.0, cloud Linux, 31 December 2026

3.36.0 (the published version), 3.56.0 (`846c4372`) and 3.58.0 (`b760b1b0`) in turns on one machine: 4 virtual cores, 15 GB
of memory, no graphics card, .NET SDK 10.0.400. This machine was slower than the one of the day before, so compare only
within this section. The documents and the method are those of the sections below, with three made for this one: six
photos of 12 megapixels, one a page, as progressive and as ordinary JPEGs, and a page of Chinese text without its font.

### The app

Medians of 7 or 8 launches and 5 runs of the rest. Processor time includes opening the document.

| What | Document | 3.36.0 | 3.56.0 | 3.58.0 |
|---|---|---|---|---|
| Launch until page 1 is drawn | court ruling | 1.30 s | 1.32 s | 1.32 s |
| | book, 232 pages | 1.28 s | 1.22 s | 1.22 s |
| | signed contract | 1.54 s | 1.56 s | 1.60 s |
| First search, waiting time | book | 3.3 s | 2.0 s | 2.1 s |
| 30 page turns, processor time | book | 2.6 s | 2.7 s | 2.5 s |
| 18 page turns, processor time | signed contract | 7.3 s | 7.7 s | 7.5 s |
| Scroll end to end, processor time | signed contract | 14.0 s | 14.5 s | 14.5 s |
| Three zoom steps, single page, processor time | budget with charts | 3.7 s | 1.7 s | 1.7 s |
| Redact a word everywhere and save, waiting time | book | 6.1 s | 6.0 s | 7.0 s |
| 5 page turns, processor time | progressive photos | 4.4 s | 3.3 s | 3.7 s |
| | ordinary photos | 2.8 s | 1.8 s | 1.6 s |

| Most memory in use (resident) | 3.36.0 | 3.56.0 | 3.58.0 |
|---|---|---|---|
| No document | 221 MB | 233 MB | 236 MB |
| Report with maps, 4 pages | 415 MB | 423 MB | 427 MB |
| Book, 30 page turns | 338 MB | 320 MB | 319 MB |
| Book, three searches | 418 MB | 434 MB | 421 MB |
| Book, redact and save | 444 MB | 474 MB | 489 MB |
| Budget, three zoom steps, single page | 481 MB | 337 MB | 340 MB |
| Signed contract, 18 page turns | 547 MB | 595 MB | 570 MB |
| Signed contract, scrolled end to end | 1169 MB | 1157 MB | 1090 MB |
| Progressive photos, 5 page turns | 441 MB | 468 MB | 412 MB |
| Ordinary photos, 5 page turns | 328 MB | 311 MB | 303 MB |

| Size on disk, Linux x64, with the scenario runner | 3.36.0 | 3.56.0 | 3.58.0 |
|---|---|---|---|
| Everything | 75.6 MB | 87.5 MB | 107.5 MB |
| The program file | 61.3 MB | 73.2 MB | 73.6 MB |

- **Redacting and saving** takes about a second longer in the book, because 3.58.0 also finds words that a hyphen splits at the
  end of a line (#1372) and reads each page once more for that. The engine alone takes 6.7 to 7.2 s in 3.58.0, 6.2 to 6.3 s in
  3.56.0, and 6.0 to 6.3 s in a build of 3.58.0 without that search, in three rounds each. Some later searches in
  the app take 240 ms instead of 120, probably for the same reason.
- **The size** grew by 20.0 MB. 19.5 MB of that is one file, the font for Chinese, Japanese and Korean (3.57.0). Splitting
  `Excise.Core` further and everything else since 3.56.0 add 0.5 MB.
- **The Chinese font** is opened only when a page needs it. On a machine without such a font the page of Chinese text then
  peaks at 265 MB, against 262 MB in 3.56.0, and opens as fast.
- **Photos:** since 3.57.0 Excise decodes every JPEG itself. Progressive ones cost about 10% more processor time than in
  3.56.0 and ordinary ones do not. The app needs less memory for both. Drawing alone, without the app, peaks at 247 MB
  instead of 140 for the progressive photos. On Macs the difference in time is larger: a page with a progressive photo took
  1.4 to 1.6 times as long there when the decoder was changed.

### The engine

Each number adds up the fastest of three rounds for every document, or of two for copying.

| What | Documents | 3.36.0 | 3.56.0 | 3.58.0 |
|---|---|---|---|---|
| Open | 13 | 26 ms | 28 ms | 28 ms |
| Open and draw page 1 at 120 dpi | 13 | 1.52 s | 1.36 s | 1.37 s |
| Draw the first 8 pages | 13 | 5.4 s | 5.4 s | 5.4 s |
| Draw 6 progressive photos | 1 | 2.4 s | 2.5 s | 2.5 s |
| Draw 6 ordinary photos | 1 | 1.8 s | 1.8 s | 1.7 s |
| Read the text of the first 8 pages | 13 | 0.92 s | 0.93 s | 0.94 s |
| Copy the first 8 pages with formatting | 7 | 5.0 s | 3.7 s | 3.7 s |
| Search every page for "the" | 7 | 4.3 s | 3.1 s | 3.1 s |
| Save | 13 | 0.88 s | 0.92 s | 0.91 s |
| Redact "the" everywhere and save | 7 | 30.6 s | 27.3 s | 27.0 s |
| Redact "agreement" everywhere and save | 7 | 17.0 s | 19.4 s | 20.5 s |

## 3.56.0, cloud Linux, 30 December 2026

3.36.0 (the published version), 3.52.0 (`f8c75091`) and 3.56.0 (`846c4372`) in turns on one machine: 4 virtual cores, 15 GB
of memory, no graphics card, .NET SDK 10.0.400. The machine was faster than the day before, so compare only within this
section. The documents and the method are those of the section below.

### The app

Medians of 7 or 8 launches and 5 runs of the rest. Processor time includes opening the document.

| What | Document | 3.36.0 | 3.52.0 | 3.56.0 |
|---|---|---|---|---|
| Launch until page 1 is drawn | court ruling | 1.21 s | 1.24 s | 1.24 s |
| | book, 232 pages | 1.18 s | 1.13 s | 1.14 s |
| | signed contract | 1.36 s | 1.36 s | 1.40 s |
| First search, waiting time | book | 2.6 s | 1.7 s | 1.6 s |
| 30 page turns, processor time | book | 1.8 s | 1.8 s | 1.9 s |
| 18 page turns, processor time | signed contract | 5.8 s | 5.8 s | 5.8 s |
| Scroll end to end, processor time | signed contract | 10.3 s | 10.7 s | 11.2 s |
| Three zoom steps, single page, processor time | budget with charts | 2.7 s | 1.3 s | 1.2 s |
| Redact a word everywhere and save, waiting time | book | 5.0 s | 4.8 s | 5.3 s |

| Most memory in use (resident) | 3.36.0 | 3.52.0 | 3.56.0 |
|---|---|---|---|
| No document | 221 MB | 232 MB | 235 MB |
| Report with maps, 4 pages | 414 MB | 415 MB | 427 MB |
| Book, 30 page turns | 338 MB | 310 MB | 317 MB |
| Book, three searches | 539 MB | 377 MB | 416 MB |
| Book, redact and save | 567 MB | 595 MB | 606 MB |
| Budget, three zoom steps, single page | 479 MB | 332 MB | 342 MB |
| Signed contract, 18 page turns | 657 MB | 611 MB | 615 MB |
| Signed contract, scrolled end to end | 1412 MB | 1121 MB | 1174 MB |

The app on disk takes 87.5 MB in 3.56.0 and 86.9 MB in 3.52.0, both built with the scenario runner. Splitting
`Excise.Core` into libraries and all else since 3.52.0 add 0.6 MB together.

- **The check for harmful content (3.53.0)** runs once after a document opens. For the book it takes about 25 ms of
  processor time and leaves 16 MB more in use: 273 MB right after opening, against 257 MB in 3.52.0. A build of 3.56.0
  without the check takes 258 MB, so the check is the cause. The budget is ready in 128 ms instead of 100 ms, and in 98 ms
  without the check. These are medians of 8 runs.
- **Three searches in the book:** the 39 MB between 3.52.0 and 3.56.0 did not repeat. In a second set of 5 runs both peaked
  at about 423 MB, and 3.52.0 varies between 363 and 427 MB.
- Scrolling and redacting differ by less than the runs of one version do.

### The engine

Each number adds up the fastest of three rounds for every document.

| What | Documents | 3.36.0 | 3.52.0 | 3.56.0 |
|---|---|---|---|---|
| Open | 13 | 20 ms | 21 ms | 23 ms |
| Open and draw page 1 at 120 dpi | 13 | 1.24 s | 1.11 s | 1.11 s |
| Draw the first 8 pages | 13 | 4.4 s | 4.5 s | 4.5 s |
| Read the text of the first 8 pages | 13 | 0.76 s | 0.77 s | 0.77 s |
| Copy the first 8 pages with formatting | 7 | 4.2 s | 3.0 s | 3.0 s |
| Search every page for "the" | 7 | 3.6 s | 2.6 s | 2.6 s |
| Save | 13 | 0.64 s | 0.66 s | 0.64 s |
| Redact "the" everywhere and save | 7 | 25.4 s | 22.8 s | 22.8 s |
| Redact "agreement" everywhere and save | 7 | 14.3 s | 17.6 s | 16.3 s |

**Damaged files:** nine copies of three documents, each with its end cut off, a wrong start address or 4,000 empty bytes in
the middle. 3.56.0 opens all nine, each in 1 to 43 ms. 3.36.0 and 3.52.0 could not open one of them. The book with
empty bytes takes 14 ms instead of 9; the others take as long as before.

## 3.20.0 to 3.52.0, cloud Linux, 29 December 2026

Seven versions in turns on one machine: 4 virtual cores, 15 GB of memory, no graphics card, .NET SDK 10.0.400. 3.20.0 to
3.36.0 are the published versions; 3.48.0 (`ac132e4e`), 3.50.0 (`7f6e5e34`) and 3.52.0 (`f8c75091`) were not published when
measured. The machine was busier than in the sections below, so compare only within this section.

### The app

The Native AOT app on a virtual screen (Xvfb, 1440 × 900). Medians of 5 launches and 3 runs of the rest. Processor time
includes opening the document, because 3.20.0 did much of its work then.

| What | Document | 3.20.0 | 3.25.0 | 3.30.0 | 3.36.0 | 3.48.0 | 3.50.0 | 3.52.0 |
|---|---|---|---|---|---|---|---|---|
| Launch until page 1 is drawn | court ruling | 1.42 s | 1.39 s | 1.41 s | 1.39 s | 1.42 s | 1.36 s | 1.38 s |
| | book, 232 pages | 1.47 s | 1.31 s | 1.34 s | 1.38 s | 1.30 s | 1.33 s | 1.27 s |
| | signed contract | 1.54 s | 1.54 s | 1.64 s | 1.65 s | 1.69 s | 1.63 s | 1.65 s |
| Open, processor time | book | 3.1 s | 0.3 s | 0.3 s | 0.3 s | 0.3 s | 0.3 s | 0.3 s |
| First search, waiting time | book | 0.1 s | 2.0 s | 2.0 s | 3.8 s | 2.2 s | 2.2 s | 2.4 s |
| Open and first search, processor time | book | 3.2 s | 2.4 s | 2.4 s | 4.4 s | 2.5 s | 2.6 s | 2.9 s |
| 30 page turns, processor time | book | 5.1 s | 2.7 s | 2.8 s | 2.8 s | 2.9 s | 2.7 s | 2.8 s |
| 18 page turns, processor time | signed contract | 8.3 s | 7.4 s | 8.2 s | 7.5 s | 7.9 s | 7.8 s | 8.0 s |
| Scroll end to end, processor time | signed contract | 12.5 s | 13.8 s | 13.4 s | 14.3 s | 14.0 s | 13.8 s | 13.5 s |
| Three zoom steps, single page, processor time | budget with charts | 4.4 s | 3.9 s | 4.3 s | 3.9 s | 1.7 s | 1.8 s | 1.8 s |
| Redact a word everywhere and save, waiting time | book | 8.2 s | 7.3 s | 6.6 s | 7.4 s | 8.5 s | 8.3 s | 7.0 s |

| Most memory in use (resident) | 3.20.0 | 3.25.0 | 3.30.0 | 3.36.0 | 3.48.0 | 3.50.0 | 3.52.0 |
|---|---|---|---|---|---|---|---|
| No document | 183 MB | 212 MB | 220 MB | 219 MB | 226 MB | 229 MB | 232 MB |
| Report with maps, 4 pages | 418 MB | 400 MB | 412 MB | 410 MB | 413 MB | 417 MB | 422 MB |
| Book, 30 page turns | 414 MB | 324 MB | 340 MB | 342 MB | 316 MB | 310 MB | 307 MB |
| Book, three searches | 412 MB | 401 MB | 415 MB | 414 MB | 418 MB | 409 MB | 424 MB |
| Book, redact and save | 437 MB | 423 MB | 450 MB | 455 MB | 462 MB | 468 MB | 488 MB |
| Budget, three zoom steps, single page | 562 MB | 483 MB | 488 MB | 493 MB | 324 MB | 329 MB | 330 MB |
| Budget, three zoom steps, scrolling view | 412 MB | 309 MB | 320 MB | 323 MB | 339 MB | 343 MB | 342 MB |
| Signed contract, 18 page turns | 706 MB | 560 MB | 570 MB | 556 MB | 580 MB | 592 MB | 604 MB |
| Signed contract, scrolled end to end | 987 MB | 1142 MB | 1094 MB | 1127 MB | 1094 MB | 1120 MB | 1018 MB |

| Size | 3.20.0 | 3.25.0 | 3.30.0 | 3.36.0 | 3.48.0 | 3.50.0 | 3.52.0 |
|---|---|---|---|---|---|---|---|
| The app on disk, Linux x64 | 66 MB | 71 MB | 75 MB | 76 MB | 81 MB | 85 MB | 87 MB |
| Published download with the command line, Linux x64 | 40.0 MB | 46.7 MB | 49.0 MB | 49.2 MB | | | |

Runs of one version differ by up to 25% in waiting and processor time, so small steps between versions are noise.

- **Opening and searching:** 3.20.0 read the text of every page as soon as a document opened. Since 3.23.0 (#2311) that
  waits for the first search, which therefore takes longer than in 3.20.0. Every open costs a tenth of the processor time.
- **3.36.0 searched slowly** because of how it read signs drawn late in a page (#2802). `67e37e9f` corrected it, for the
  first version published after 3.36.0.
- **The first search of 3.52.0** takes about 0.2 s longer than that of 3.50.0, less than the runs differ. The change behind it
  is that Find and redaction read pages the same way (#2969, 3.51.0). It was also seen in a separate measurement.
- **Zooming in single page** got faster and lighter with the one page view (#2873).
- **18 page turns through the contract** peaked at 944 MB in a build of 3.43.0, with 9.2 s of processor time. #2919 corrected
  that in 3.48.0; neither 3.43.0 nor another version with it was published.
- **Without a document** the app takes 49 MB more than 3.20.0. 20 MB of that came between 3.22.0 (187 MB) and 3.23.1 (209 MB),
  which updated Avalonia from 12.1.2 to 12.2.2 and brought the new toolbar and sidebar. Which of them it is was not measured.
- **After scrolling through the contract** the memory falls back by itself after about half a minute: from 951 to 312 MB in
  3.36.0, and from 881 to 271 MB in 3.52.0 (one run each).
- **The app on disk** grew by 31%, about 20 MB, all of it in the program file.

### The engine

Without a window, compiled just in time with tiering off. Each number adds up the faster of two rounds for every document.

| What | Documents | 3.20.0 | 3.25.0 | 3.30.0 | 3.36.0 | 3.48.0 | 3.50.0 | 3.52.0 |
|---|---|---|---|---|---|---|---|---|
| Open | 13 | 34 ms | 32 ms | 30 ms | 42 ms | 32 ms | 35 ms | 32 ms |
| Open and draw page 1 at 120 dpi | 13 | 1.46 s | 1.80 s | 1.76 s | 1.78 s | 1.69 s | 1.63 s | 1.56 s |
| Draw the first 8 pages | 13 | 6.6 s | 6.0 s | 6.0 s | 6.0 s | 6.0 s | 6.3 s | 6.3 s |
| Read the text of the first 8 pages | 13 | 0.96 s | 1.04 s | 1.04 s | 1.09 s | 1.03 s | 1.03 s | 1.12 s |
| Copy the first 8 pages | 7 | 1.0 s | 1.6 s | 3.9 s | 5.6 s | 4.2 s | 4.3 s | 4.2 s |
| Search every page for "the" | 7 | 3.2 s | 3.4 s | 3.4 s | 5.0 s | 3.4 s | 3.5 s | 3.5 s |
| Save | 13 | 0.86 s | 0.88 s | 0.96 s | 0.95 s | 0.92 s | 0.94 s | 1.02 s |
| Redact "agreement" and save, without the contract | 6 | 5.1 s | 4.9 s | 5.4 s | 5.4 s | 4.7 s | 5.3 s | 4.9 s |
| Redact "agreement" and save, the contract | 1 | 9.0 s | 18.7 s | 18.8 s | 20.8 s | 14.5 s | 15.5 s | 18.5 s |

- **Copying** does more. 3.20.0 copied plain text. 3.24.0 added formatting, and 3.30.0 reads paragraphs, lists and tables from
  the layout. In 3.52.0, one document of the seven takes 1.8 of the 4.2 s.
- **Redacting the contract** takes about twice as long, other documents do not. Since 3.22.0 redaction also looks for the
  word in the parts of a page's code that draw nothing (#2256, #2257). A profile of 3.20.0 and 3.25.0 shows that step as
  7.3 s of the 8 s added. It weighs most on pages with very much code.
- **Older PostScript fonts (Type 1)** draw slower since 3.50.0, everywhere but on the Mac: 8 pages of a paper set in them take
  0.56 s instead of 0.28 s. Their letters were too light and are now drawn from their outlines (`8184c0c7`).

## 3.36.0 to 3.49.0, cloud Linux, 29 December 2026

3.36.0 (`v3.36.0`), 3.39.0 (`d2d101f8`) and 3.42.0 (`b75344c2`), measured in turns on the same machine:
4 virtual cores of an Intel Xeon at 2.80 GHz, 15 GB of memory, no graphics card, .NET SDK 10.0.400.

### The app

The Native AOT app on a virtual screen (Xvfb, 1440 × 900). Medians of 6 launches, 10 openings and 3 runs of the rest.
Launch is slower here than on a computer with a graphics card.

| What | Document | 3.36.0 | 3.39.0 | 3.42.0 |
|---|---|---|---|---|
| Launch until the window shows | court ruling, 27 pages | 1167 ms | 1167 ms | 1161 ms |
| Launch until page 1 is drawn | court ruling, 27 pages | 1490 ms | 1460 ms | 1459 ms |
| | book, 232 pages | 1467 ms | 1470 ms | 1459 ms |
| | signed contract, 19 drawn pages | 1866 ms | 1875 ms | 1849 ms |
| Open in a running app, everything loaded | court ruling | 60 ms | 56 ms | 56 ms |
| | book | 165 ms | 179 ms | 179 ms |
| 30 page turns, processor time | book | 2.62 s | 2.77 s | 2.66 s |
| Scroll end to end, processor time | signed contract | 9.9 s | 11.1 s | 10.0 s |
| Three zoom steps, processor time | budget with charts, 184 pages | 0.79 s | 0.80 s | 0.81 s |
| Search the whole document | book | 4.60 s | 2.42 s | 2.43 s |
| Redact a word everywhere and save | book | 9.3 s | 8.9 s | 9.0 s |

Runs of the same version differ by up to 10% in scrolling and page turns, so those differences are noise. The 14 ms
for opening the book are the time of one more garbage collection (generation 1), not of slower code: opening allocates
the same 25.4 MB in every version. The assistant, new in 3.38.0, adds 1 MB of allocation at launch, and since then that
collection usually falls within the opening. 3.37.0 is as slow in the runs where it does: a median of 181 ms, against
160 ms without it.

| Most memory in use (resident) | 3.36.0 | 3.39.0 | 3.42.0 |
|---|---|---|---|
| No document | 199 MB | 203 MB | 207 MB |
| Report with maps, 4 pages | 361 MB | 360 MB | 359 MB |
| Book, 30 page turns | 296 MB | 298 MB | 300 MB |
| Budget, three zoom steps | 308 MB | 309 MB | 306 MB |
| Signed contract, scrolled end to end | 1029 MB | 948 MB | 1075 MB |

Without a document 3.42.0 takes a few megabytes more; its program file is also 3.4 MB larger than that of 3.36.0.

The signed contract varies by 80 to 200 MB between runs of one version. Its pages have hardly any text: the letters are
drawn as shapes, with up to 49,000 curves and lines on a page.

### The engine

Without a window, compiled just in time with tiering off. Each number adds up the fastest run of every document.

| What | Documents | 3.36.0 | 3.39.0 | 3.42.0 |
|---|---|---|---|---|
| Open | 13 | 40 ms | 39 ms | 39 ms |
| Open and draw page 1 at 120 dpi | 13 | 1935 ms | 1951 ms | 1864 ms |
| Draw the first 8 pages | 13 | 6610 ms | 6665 ms | 6470 ms |
| Read the text of the first 8 pages | 13 | 919 ms | 895 ms | 889 ms |
| Copy the first 8 pages with formatting | 7 | 5840 ms | 4186 ms | 4269 ms |
| Search every page for "the" | 7 | 4506 ms | 2962 ms | 2982 ms |
| Save | 13 | 1164 ms | 1161 ms | 1167 ms |
| Redact "the" everywhere and save | 7 | 34.5 s | 32.9 s | 32.8 s |
| Redact "agreement" everywhere and save | 7 | 16.2 s | 16.0 s | 16.0 s |

Differences under about 3% are noise. Memory allocated went down or stayed within 2% in every row. The peak memory of
the copying run went from 190 to 210 MB.

### One page view instead of two (3.43.0)

The page view before (`b75344c2`) and after #2873 (`c2f4e38d`), on the same kind of machine. An off-screen window of
1280 × 900, drawn in software, one run each. Medians in milliseconds unless a row says otherwise; 1x and 2x are the
display scale. "Map" is a USGS fact sheet of 4 pages, "book" is 200 pages of text. Differences under about 10% are noise.

| What | Book, 1x | Map, 1x | Book, 2x | Map, 2x |
|---|---|---|---|---|
| Page turn, single page | 44 → 44 | 39 → 41 | 45 → 54 | 39 → 51 |
| Slowest page turns (95th percentile), single page | 61 → 62 | 45 → 51 | 58 → 74 | 43 → 97 |
| Jump, single page | 95 → 83 | 25 → 33 | 163 → 90 | 26 → 57 |
| Page turn, scrolling view | 50 → 54 | 39 → 37 | 51 → 54 | 47 → 47 |
| Scrolling, one frame (95th percentile) | 34 → 34 | 22 → 20 | 64 → 66 | 31 → 31 |
| Pick the typewriter | 27 → 29 | 27 → 26 | 29 → 39 | 26 → 40 |
| Leave the typewriter | 46 → 33 | 47 → 28 | 80 → 43 | 74 → 41 |
| Zoom, single page | 62 → 62 | 464 → 246 | 163 → 94 | 1535 → 721 |
| Peak memory after using tools | 397 → 341 MB | 478 → 427 MB | 762 → 548 MB | 896 → 681 MB |
| Peak memory after turning pages in single page | 346 → 475 MB | 363 → 377 MB | 567 → 659 MB | 463 → 532 MB |

- Zooming the map from 100 to 500% in single page at 2x went from 5755 to 89 ms, and its peak memory from 1441 to 845 MB.
  This was measured before the last commit of #2873.
- Page turns in single page are about 10 ms slower at 2x. Part of that is getting the page after next ready while idle,
  which this measurement counts and a reader does not wait for. How large that part is was not measured.
- Single page kept up to 200 MB of page parts, as the scrolling view does. Before, it kept six pages, up to 160 MB. Since
  #2919 it keeps four pages.
- The scrolling view is sharper above 250% and uses more memory there. The map at 2x peaks at 865 MB instead of 701 at
  300%, and at 1074 MB instead of 835 at 500%.

### 3.43.0 with the one page view

The app as in the first table, 3.42.0 (`b75344c2`) and 3.43.0 so far (`8cd5cb23`) in turns. Medians of 5 launches and
3 runs of the rest. Processor time, and the most memory in use (resident).

| What | Document | 3.42.0 | 3.43.0 | Memory 3.42.0 | Memory 3.43.0 |
|---|---|---|---|---|---|
| Launch until page 1 is drawn | court ruling | 1504 ms | 1524 ms | 278 MB | 275 MB |
| | book | 1462 ms | 1432 ms | 240 MB | 241 MB |
| | signed contract | 1895 ms | 1885 ms | 441 MB | 444 MB |
| 30 page turns, single page | book | 2.77 s | 2.74 s | 296 MB | 378 MB |
| 18 page turns, single page | signed contract | 4.5 s | 5.9 s | 450 MB | 870 MB |
| Scroll end to end | signed contract | 9.5 s | 10.2 s | 968 MB | 1003 MB |
| Three zoom steps, single page | budget with charts | 3.5 s | 0.88 s | 482 MB | 308 MB |
| Three zoom steps, scrolling view | budget with charts | 0.84 s | 0.85 s | 302 MB | 316 MB |

- Turning the contract's heavy pages in single page takes about a third more processor time and almost twice the memory.
  10 seconds later the memory was still in use: the .NET heap held 520 MB instead of 144 MB. #2919 corrects this, see below.
- Zooming in single page takes a quarter of the processor time.
- Launch, scrolling and zoom in the scrolling view differ by no more than runs of one version do.

### Less memory in single page (3.48.0)

3.42.0, 3.43.0 before #2919, and 3.43.0 with it, in the published app. #2919 is first released in 3.48.0. Medians of 3 runs,
unless a row says otherwise. These runs turn more pages than the table above, so compare only within this table.

| What | Document | 3.42.0 | Before #2919 | With #2919 |
|---|---|---|---|---|
| Peak memory, 18 pages on and 10 back | signed contract | 612 MB | 1050 MB | 599 MB |
| .NET heap after the 18 pages | signed contract | 62 MB | 468 MB | 58 MB |
| Processor time for the 18 pages | signed contract | 3.3 s | 5.1 s | 3.7 s |
| Peak memory, 30 pages | book | 340 MB | 418 MB | 312 MB |
| Memory held after scrolling to the end | signed contract | 1029 MB | 1015 MB | 835 MB |
| Peak memory while scrolling | signed contract | 1090 MB | 1183 MB | 1183 MB |
| Page turn, one run | signed contract | 51 ms | 52 ms | 51 ms |
| Back and forth between two pages 5 apart | signed contract | 50 ms | 48 ms | about 290 ms |
| | book | 50 ms | 56 ms | 76 ms |

Going back and forth between pages far apart is slower, because only four pages are kept and the page is drawn again. The old
page stays on screen until then.

### Copying tables without tags (3.45.0)

3.45.0 looks for the lines and columns of tables that have no tags (#2621), so copying takes about 6% longer. Before is
3.44.0. The first 8 pages of each document with formatting, the fastest of 12 passes in milliseconds, on the same kind of
machine and with the same program as "The engine".

| Document | 3.44.0 | 3.45.0 |
|---|---|---|
| Court ruling | 104 | 115 |
| European Commission report | 173 | 217 |
| Foss primer | 1635 | 1662 |
| Testimony with tables | 157 | 204 |
| IRS Publication 509 | 523 | 555 |
| Public law | 167 | 178 |
| All six | 2759 | 2932 |

The peak memory went from 212 to 215 MB.

### Copying documents with many tables, faster again (3.49.0)

#2921 wins most of the time back that reading tables without tags cost. The drawn lines of a page are read
without loading its fonts, and a page with too few lines or dots for a table is not looked at further. The
pasted text is the same: 15,883 selections from 816 PDFs were compared.

First 8 pages with formatting, fastest of 40 passes in one cloud container, the three versions taking turns, in
milliseconds. The container is a different one from the table above, so compare only within a table.

| Document | 3.44.0 | 3.47.0 | with #2921 |
|---|---|---|---|
| Court ruling | 79 | 97 | 84 |
| European Commission report | 152 | 165 | 135 |
| Testimony with tables | 140 | 151 | 149 |
| IRS Publication 509 | 397 | 404 | 403 |
| Public law | 127 | 134 | 127 |
| Foss primer | 1222 | 1228 | 1228 |
| All six | 2117 | 2179 | 2126 |

Single values vary by about a tenth between runs here. In the testimony, finding the tables itself took about 29 ms
before and takes about 8 ms now.

### Not measured

macOS and Windows, frames as a screen shows them, Android, and the Altona and IRS files of
`tests/gui-perf-scenarios.json` and `tests/reference-performance/fixtures.json`, whose websites the cloud can't reach.

## Mac

Last recorded on Marc's Mac, and older than all versions above:

| Record | Last run | Version |
|---|---|---|
| `tests/reference-performance/baseline.json` | 14 September 2026 | not recorded in the file |
| `tests/gui-perf-history.jsonl` | 16 October 2026 | 258 commits after 3.17.0 |
