# Speed and memory by version

Numbers from one machine compare only with each other. The Mac's own records are listed at the end.

## Cloud Linux, 29 December 2026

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
| | signed contract, 19 scanned pages | 1866 ms | 1875 ms | 1849 ms |
| Open in a running app, everything loaded | court ruling | 60 ms | 56 ms | 56 ms |
| | book | 165 ms | 179 ms | 179 ms |
| 30 page turns, processor time | book | 2.62 s | 2.77 s | 2.66 s |
| Scroll end to end, processor time | signed contract | 9.9 s | 11.1 s | 10.0 s |
| Three zoom steps, processor time | budget with charts, 184 pages | 0.79 s | 0.80 s | 0.81 s |
| Search the whole document | book | 4.60 s | 2.42 s | 2.43 s |
| Redact a word everywhere and save | book | 9.3 s | 8.9 s | 9.0 s |

Runs of the same version differ by up to 10% in scrolling and page turns, so those differences are noise. The 14 ms
for opening the book are not: they came back in both sets of runs. They fall after page 1 is shown, while the rest of
the window loads, and the short document does not have them. Which change causes them is not known.

| Most memory in use (resident) | 3.36.0 | 3.39.0 | 3.42.0 |
|---|---|---|---|
| No document | 199 MB | 203 MB | 207 MB |
| Report with maps, 4 pages | 361 MB | 360 MB | 359 MB |
| Book, 30 page turns | 296 MB | 298 MB | 300 MB |
| Budget, three zoom steps | 308 MB | 309 MB | 306 MB |
| Signed contract, scrolled end to end | 1029 MB | 948 MB | 1075 MB |

Without a document 3.42.0 takes a few megabytes more; its program file is also 3.4 MB larger than that of 3.36.0.

The signed contract varies by 80 to 200 MB between runs of one version. Its pages are large scans.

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

### Not measured

macOS and Windows, frames as a screen shows them, Android, and the Altona and IRS files of
`tests/gui-perf-scenarios.json` and `tests/reference-performance/fixtures.json`, whose websites the cloud can't reach.

## Mac

Last recorded on Marc's Mac, and older than all three versions above:

| Record | Last run | Version |
|---|---|---|
| `tests/reference-performance/baseline.json` | 14 September 2026 | not recorded in the file |
| `tests/gui-perf-history.jsonl` | 16 October 2026 | 258 commits after 3.17.0 |
