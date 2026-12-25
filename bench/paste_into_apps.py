#!/usr/bin/env python3
"""Pastes saved clipboards into LibreOffice Writer and Pages with a real Paste, for bench/run-copy-bench.sh.

TOOLING, not a gate. macOS only. It TAKES OVER THE CLIPBOARD, and for Pages also the screen and the
keyboard. bench/run-copy-bench.sh normally opens each copied HTML or RTF file instead, which needs neither;
this checks that a paste gives the same, and shows which of the formats on the clipboard each app picks.

    bench/paste_into_apps.py <copies> <out>
    ... --apps libreoffice --only '*.libreoffice.all'

<copies> has a directory for each reader, with <source>.<program>.<selection>.{html,rtf,txt}, as the
"copies" of a --keep run and bench/copy_from_readers.py write them. Every format of a copy goes on the
clipboard together. Writes <out>/<reader>/<source>.<program>.<selection>.{paste-libreoffice,paste-pages}.docx.
"""
import argparse, fnmatch, pathlib, subprocess, sys, tempfile, time

OFFICE = "/Applications/LibreOffice.app/Contents/MacOS/soffice"
BASIC = {
    "script.xlb": """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE library:library PUBLIC "-//OpenOffice.org//DTD OfficeDocument 1.0//EN" "library.dtd">
<library:library xmlns:library="http://openoffice.org/2000/library" library:name="Standard" library:readonly="false" library:passwordprotected="false">
 <library:element library:name="CopyBench"/>
</library:library>""",
    "CopyBench.xba": """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE script:module PUBLIC "-//OpenOffice.org//DTD OfficeDocument 1.0//EN" "module.dtd">
<script:module xmlns:script="http://openoffice.org/2000/script" script:name="CopyBench" script:language="StarBasic">
Sub PasteInto(target As String)
  Dim hidden(0) As New com.sun.star.beans.PropertyValue
  hidden(0).Name = &quot;Hidden&quot;
  hidden(0).Value = True
  document = StarDesktop.loadComponentFromURL(&quot;private:factory/swriter&quot;, &quot;_blank&quot;, 0, hidden())
  createUnoService(&quot;com.sun.star.frame.DispatchHelper&quot;).executeDispatch(document.CurrentController.Frame, &quot;.uno:Paste&quot;, &quot;&quot;, 0, Array())
  Dim filter(0) As New com.sun.star.beans.PropertyValue
  filter(0).Name = &quot;FilterName&quot;
  filter(0).Value = &quot;MS Word 2007 XML&quot;
  document.storeToURL(target &amp; &quot;.part&quot;, filter())
  document.close(True)
  Name ConvertFromURL(target &amp; &quot;.part&quot;) As ConvertFromURL(target)
End Sub
</script:module>""",
}
FILL = """
ObjC.import('AppKit');
function run([stem]) {
  const board = $.NSPasteboard.generalPasteboard;
  board.clearContents;
  for (const [type, ending] of [['public.html', 'html'], ['public.rtf', 'rtf'], ['public.utf8-plain-text', 'txt']]) {
    const data = $.NSData.dataWithContentsOfFile(stem + '.' + ending);
    if (!data.isNil()) board.setDataForType(data, type);
  }
}
"""
PAGES = """
on run {target}
  with timeout of 60 seconds
    tell application "Pages"
      activate
      set pasted to make new document
      delay 0.6
      tell application "System Events" to set frontApp to name of first process whose frontmost is true
      if frontApp is not "Pages" or id of front document is not id of pasted then
        close pasted saving no
        error "another window is in front"
      end if
      tell application "System Events" to keystroke "v" using command down
      repeat 40 times
        delay 0.25
        if (count of characters of body text of pasted) > 0 then exit repeat
      end repeat
      delay 0.5
      export pasted to POSIX file target as Microsoft Word
      close pasted saving no
    end tell
  end timeout
end run
"""


def script(source, *args, language="AppleScript"):
    subprocess.run(["osascript", "-l", language, "-", *map(str, args)], input=source, text=True, check=True, timeout=90,
                   stdout=subprocess.DEVNULL)


class Writer:
    """LibreOffice Writer in a profile of its own, so that an open LibreOffice is left alone. A Basic macro pastes: the
    Python that comes with LibreOffice can only be started by LibreOffice itself on a current macOS."""

    def __init__(self):
        self.profile = tempfile.TemporaryDirectory(prefix="copy-bench-office-")
        self.command = [OFFICE, "-env:UserInstallation=file://" + self.profile.name, "--invisible", "--norestore", "--nologo",
                        "--nofirststartwizard"]
        # The first start writes a new profile's own macro library, so ours goes in after it.
        subprocess.run([*self.command, "--terminate_after_init"], check=True, timeout=90, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        library = pathlib.Path(self.profile.name) / "user/basic/Standard"
        for name, text in BASIC.items():
            (library / name).write_text(text)

    def paste(self, target):
        target.unlink(missing_ok=True)
        subprocess.run([*self.command, f'macro:///Standard.CopyBench.PasteInto("{target.as_uri()}")'],
                       check=True, timeout=90, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        if not target.exists():
            raise RuntimeError("LibreOffice saved nothing")

    def quit(self):
        self.profile.cleanup()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("copies", type=pathlib.Path)
    parser.add_argument("out", type=pathlib.Path)
    parser.add_argument("--apps", default="libreoffice,pages")
    parser.add_argument("--only", default="*", help="which copies, by name, such as '*.all'")
    args = parser.parse_args()
    copies = sorted(p.with_suffix("") for p in args.copies.resolve().glob("*/*.txt") if fnmatch.fnmatch(p.stem, args.only))
    old = subprocess.run(["pbpaste"], capture_output=True).stdout
    failed = 0
    try:
        for app in args.apps.split(","):
            writer = Writer() if app == "libreoffice" else None
            for copy in copies:
                target = args.out.resolve() / copy.parent.name / f"{copy.name}.paste-{app}.docx"
                target.parent.mkdir(parents=True, exist_ok=True)
                try:
                    script(FILL, copy, language="JavaScript")
                    writer.paste(target) if writer else script(PAGES, target)
                    print(app, copy.parent.name, copy.name, flush=True)
                except Exception as error:
                    failed += 1
                    print(app, copy.parent.name, copy.name, "FAILED:", error, flush=True)
            if writer:
                writer.quit()
    finally:
        subprocess.run(["pbcopy"], input=old)
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
