#!/usr/bin/env python3
"""Real DjVu files from public test collections, to try the reader in Excise.Formats by hand.

Each collection is a Git repository, pinned by commit, of which only the listed files are fetched. Output:
test-pdfs/djvu/ (gitignored). Scanned books in several languages, articles, photos, maps and pages from several
encoders, most of them old or freely licensed. Many repositories don't say where a file is from, so none of them may
be added to this one. Files left out with "!" are recent textbooks and journal articles that a publisher sells.
"""
import sys
from pathlib import Path

from github_files import fetch_all

DEST = Path(__file__).resolve().parent.parent / "test-pdfs/djvu"
DJVU = "*.djvu"
COLLECTIONS = [
    # Folder, repository, commit, which files.
    ("djvujs", "RussCoder/djvujs", "eca3e69c966f3b7fcf0453f39029bc1e409fea8a",
     ["/library/assets/**", "!/library/assets/malliavin.djvu"]),
    ("djvunet", "DjvuNet/artifacts", "e04c36941078cbcf312b82a131121df720b92717",
     [DJVU, "!/test003C.djvu", "!/testE002.djvu", "!/testE003.djvu", "!/testE005.djvu"]),
    ("djvulibre", "barak/djvulibre", "e673d9d30e1230a08e7865442dd68a45e158b290", [DJVU]),
    ("ocrodjvu", "jwilk/ocrodjvu", "9b317314c90217432b4cd9cf6b13d19769e740dd", [DJVU]),
    ("python-djvulibre", "jwilk/python-djvulibre", "181ed40594562296d74cdb5bd91fb7b964eae25b", [DJVU]),
    ("mediawiki", "wikimedia/mediawiki", "cf34ef1432e38e977a8b46178b1fd5d8706873d4", ["/tests/phpunit/data/media/LoremIpsum.djvu"]),
    ("pywikibot", "wikimedia/pywikibot", "f42bc8e2f4d9650cc415125e24cb330a2ce8661e", [DJVU]),
    ("djvu-go", "din14970/djvu-go", "a44d6c5429f0fdde62993aa9c94789de84996863", [DJVU]),
]

# .iff holds the shapes or notes that the pages of a book in several files share.
sys.exit(fetch_all(DEST, COLLECTIONS, (".djvu", ".djv", ".iff")))
