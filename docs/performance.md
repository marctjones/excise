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

- Turning pages through large scans in single page takes about a third more processor time and almost twice the memory.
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

Last recorded on Marc's Mac, and older than all three versions above:

| Record | Last run | Version |
|---|---|---|
| `tests/reference-performance/baseline.json` | 14 September 2026 | not recorded in the file |
| `tests/gui-perf-history.jsonl` | 16 October 2026 | 258 commits after 3.17.0 |
