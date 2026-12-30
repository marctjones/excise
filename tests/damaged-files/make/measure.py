"""Runs other PDF tools on the files of this folder and writes down the best that any of them does.

    python3 measure.py [--pdfjs FOLDER] [--only damaged|hostile] [--write]
    python3 measure.py --excise path/to/excise.dll      # the same for Excise, against the lists as they are

Needs the packages pymupdf, pypdfium2, pypdf, pillow and numpy, the poppler tools, and for pdf.js a folder where
`npm install pdfjs-dist @napi-rs/canvas` was run. Every tool gets 20 seconds and 1.5 GB for a file.
"""
import argparse, collections, concurrent.futures, os, re, shutil, subprocess, sys, tempfile, time

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SEEDS = os.path.join(os.path.dirname(HERE), 'file-types', 'files', 'pdf')
SECONDS, BYTES, WORKERS = 20, 1.5 * 2 ** 30, 4
HOSTILE_WORDS = {'Ordinary', 'page', 'text'}


def one_page(tool, file, out):
    """In a process of its own: the text of the first page on stdout, its picture in out."""
    if tool == 'mupdf':
        import pymupdf
        pymupdf.TOOLS.mupdf_display_errors(False)
        page = pymupdf.open(file)[0]
        print(page.get_text()); page.get_pixmap().save(out)
    elif tool == 'pdfium':
        import pypdfium2
        page = pypdfium2.PdfDocument(file)[0]
        print(page.get_textpage().get_text_range()); page.render(scale=1).to_pil().save(out)
    elif tool == 'pypdf':
        import pypdf
        print(pypdf.PdfReader(file).pages[0].extract_text())


def commands(tool, file, out, o):
    if tool == 'poppler':
        return [['pdftotext', '-l', '1', file, '-'], ['pdftoppm', '-r', '72', '-l', '1', '-singlefile', '-png', file, out[:-4]]]
    if tool == 'pdfjs':
        return [['node', os.path.join(HERE, 'make', 'pdfjs.mjs'), o.pdfjs, file, out]]
    if tool == 'excise':
        return [['dotnet', o.excise, 'text', file, '--page', '1'], ['dotnet', o.excise, 'render', file, '--output', out, '--dpi', '72']]
    return [[sys.executable, os.path.abspath(__file__), 'page', tool, file, out]]


def run(command):
    """What the command wrote, and how it ended: ok, error, crash, time or memory."""
    with tempfile.TemporaryFile() as out:
        start = time.time()
        process = subprocess.Popen(command, stdout=out, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL)
        end = None
        while end is None:
            try:
                code = process.wait(0.05)
                end = 'ok' if code == 0 else 'crash' if code < 0 or code >= 128 else 'error'
            except subprocess.TimeoutExpired:
                try:
                    with open(f'/proc/{process.pid}/statm') as f: size = int(f.read().split()[1]) * os.sysconf('SC_PAGE_SIZE')
                except (OSError, IndexError): size = 0
                if size > BYTES or time.time() - start > SECONDS:
                    process.kill(); process.wait()
                    end = 'memory' if size > BYTES else 'time'
        out.seek(0)
        return out.read(3_000_000).decode('utf8', 'replace'), end


def measure(job):
    tool, name, file, folder, o = job
    out = os.path.join(folder, f'{tool}-{name}.png')
    ran = [run(c) for c in commands(tool, file, out, o)]
    ends = [end for _, end in ran]
    # An error of one half (Excise's and Poppler's text and drawing are two commands) is no error of the other.
    return tool, name, set(re.findall('[A-Za-z]{3,}', ran[0][0])), out, next((e for e in ends if e not in ('ok', 'error')), ends[-1])


def pixels(path):
    import numpy
    from PIL import Image
    Image.MAX_IMAGE_PIXELS = None
    if not os.path.exists(path): return None
    try:
        with Image.open(path) as image:
            return numpy.asarray(image.convert('RGB')).astype('int16') if image.width * image.height < 50_000_000 else None
    except Exception: return None


def same(a, b):
    """At most one pixel in a thousand differs visibly. A missing line of text is more than that."""
    return a is not None and b is not None and a.shape == b.shape and (abs(a - b).max(axis=2) > 64).mean() <= 0.001


def dark(image): return image is not None and bool((image.min(axis=2) < 128).any())


def lines_of(path):
    with open(path, encoding='utf8') as f: return [line.rstrip('\n').split('\t') for line in f if line.strip() and line[0] != '#']


def head_of(path):
    with open(path, encoding='utf8') as f: return ''.join(line for line in f if line[0] == '#')


def main():
    p = argparse.ArgumentParser()
    p.add_argument('--pdfjs'); p.add_argument('--only'); p.add_argument('--excise'); p.add_argument('--write', action='store_true')
    o = p.parse_args()
    tools = ['excise'] if o.excise else ['mupdf', 'pdfium', 'poppler', 'pypdf'] + (['pdfjs'] if o.pdfjs else [])
    folder = tempfile.mkdtemp(prefix='excise-damaged-')
    try:
        subprocess.run([sys.executable, os.path.join(HERE, 'make', 'make.py'), 'write', folder], check=True)
        damaged = lines_of(os.path.join(HERE, 'damaged.tsv')) if o.only != 'hostile' else []
        hostile = lines_of(os.path.join(HERE, 'hostile.tsv')) if o.only != 'damaged' else []
        files = {line[0]: os.path.join(folder, line[0] + '.pdf') for line in damaged + hostile}
        files.update({'seed ' + s: os.path.join(SEEDS, s) for s in {line[1] for line in damaged}})
        found = collections.defaultdict(dict)
        with concurrent.futures.ThreadPoolExecutor(WORKERS) as pool:
            for tool, name, words, out, end in pool.map(measure, [(t, n, f, folder, o) for n, f in files.items() for t in tools]):
                found[name][tool] = words, out, end
        report(damaged, hostile, found, tools, o)
    finally:
        shutil.rmtree(folder)


def report(damaged, hostile, found, tools, o):
    read, drawn, ends = collections.Counter(), collections.Counter(), collections.defaultdict(collections.Counter)
    seeds = {(s, t): pixels(found['seed ' + s][t][1]) for s in {line[1] for line in damaged} for t in tools}
    for line in damaged:
        name, seed = line[0], line[1]
        whole = set.intersection(*(found['seed ' + seed][t][0] for t in tools))
        texts = {t: found[name][t][0] & whole for t in tools}
        pictures = {t: same(pixels(found[name][t][1]), seeds[seed, t]) for t in tools}
        best = max(texts.values(), key=len)
        for t in tools:
            read[t] += len(texts[t]) == len(whole); drawn[t] += pictures[t]
        read['best of these'] += best == whole; drawn['best of these'] += any(pictures.values())
        if o.excise:
            if set(line[3].split()) - texts['excise'] or (line[4] == 'yes' and not pictures['excise']):
                print(name, 'text:', ' '.join(sorted(texts['excise'])) or '-', 'drawn:', pictures['excise'], '| list:', *line[3:])
        elif o.write:
            line[3:5] = [' '.join(sorted(best)), 'yes' if any(pictures.values()) else 'no']
    for line in hostile:
        got = {t: found[line[0]][t] for t in tools}
        shows = any(HOSTILE_WORDS <= words for words, _, _ in got.values())
        # A page with nothing dark on it isn't drawn, whatever the tool says.
        draws = {t: end == 'ok' and dark(pixels(out)) for t, (_, out, end) in got.items()}
        for t, (_, _, end) in got.items(): ends[t][end] += 1
        if o.excise:
            _, _, end = got['excise']
            if end not in ('ok', 'error') or (line[2] == 'yes' and not shows) or (line[3] == 'yes' and not draws['excise']):
                print(line[0], 'text:', shows, 'drawn:', draws['excise'], end, '| list:', *line[2:])
        elif o.write:
            failed = ', '.join(f'{t} {end}' for t, (_, _, end) in got.items() if end not in ('ok', 'error'))
            line[2:5] = ['yes' if shows else 'no', 'yes' if any(draws.values()) else 'no', failed or '-']
    if damaged:
        print(len(damaged), 'damaged files. Whole text of page 1:', dict(read), 'Drawn as the undamaged file:', dict(drawn))
    if hostile:
        print(len(hostile), 'hostile files.', {t: dict(c) for t, c in ends.items()})
    if o.write:
        for name, lines in (('damaged.tsv', damaged), ('hostile.tsv', hostile)):
            if lines:
                path = os.path.join(HERE, name)
                head = head_of(path)
                with open(path, 'w', encoding='utf8') as f: f.write(head + ''.join('\t'.join(line) + '\n' for line in lines))


if __name__ == '__main__':
    if sys.argv[1:2] == ['page']: one_page(*sys.argv[2:5])
    else: main()
