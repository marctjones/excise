<!-- Help > Excise Help (#2467). "#" starts a topic, "##" a heading inside it; "- " and "1. " are lists;
     **bold** names a control. **Menu > Item** must be a real menu item, and {key:id} is the command's
     shortcut on the reader's computer: UserGuideTests checks both. No links: the guide never opens a page. -->

# Read a document

Open a PDF with {key:app.open}, or drop it on the window. **File > Open in New Tab** ({key:app.openInNewTab}) keeps it beside the one you have open. Pictures and scans in JPEG, PNG and TIFF open the same way, and so do DjVu files, XPS documents (.xps and .oxps), Chinese OFD documents (.ofd) and signed files that end in .p7m.

## Move around

- Scroll, or press Space for the next page and Shift+Space for the one before.
- {key:view.goToPage} goes to a page by its number.
- After following a link, **View > Navigation > Go Back** ({key:view.goBack}) returns to where you were.
- **View > Sidebar** shows small pictures of the pages, and the document's outline if it has one.
- **View > Navigation > Bookmark This Page** ({key:view.bookmarkPage}) marks a page for you. Bookmarks stay on your computer; they are not put in the file.

## Make it easier to read

- {key:view.zoomIn} and {key:view.zoomOut} change the size. **View > Fit Width** ({key:view.zoomFitWidth}) and **View > Fit Page** ({key:view.zoomFitPage}) keep fitting when the window changes.
- **View > Page Layout > Two Pages** shows pages side by side, like an open book.
- **View > Full Screen** ({key:view.toggleFullScreen}) shows only the page. Esc leaves it.
- **View > Dark Pages** shows light text on dark. Photos keep their colours. Only the screen changes, not the file or what you print.

## A page is sideways

**View > Rotate View (Not Saved) > Right 90°** ({key:view.rotateRight}) turns what you see and leaves the file alone. To turn the page for everyone who opens the file, use **Document > Rotate Page Right 90°** ({key:document.rotateRight}) and save.

## Use the keyboard

F6 goes from the toolbar to the sidebar, the page and the find bar. On the toolbar, the left and right arrows move between buttons. **Help > Keyboard Shortcuts** lists every shortcut.

# Find and copy text

Press {key:search.open} and type. Every match is marked on the page and listed at the side. Enter goes to the next one. **Options** in the find bar can match whole words only, or ignore accents.

A scan is a picture of a page, so Find cannot read the words on it. The find bar says when the document has no text to search, or how many of its pages have none.

## Copy

- Drag over text and press {key:edit.copyText}. Word, Pages and similar programs keep the bold, italic, fonts, sizes and web links.
- To put text in another program, such as Word or an email, drag the marked text there.
- {key:edit.selectAll} selects the whole page.
- **Edit > Copy Page as Image** copies the page as a picture, to paste into a letter or a slide.
- **Edit > Copy Area as Image** copies the part you drag over.
- **View > Sidebar Panes > Copy History** lists what you copied from this document. It is cleared when you close it.

## Nothing is found

The document may be a scan: a picture of text, not text. Excise cannot read the words in a picture.

## Ask about a document

The assistant is experimental: it is new, and little tested with real models.

**View > Sidebar Panes > Assistant** answers questions about the open document, and **Summarize** sums it up. It is off until you choose who answers under **Assistant** in Preferences (Settings on a Mac):

- **Claude** answers over the internet. You need an API key from Anthropic, which charges for each question. Max, Ultra and Team plans include monthly credit.
- **A model server** is a program such as Ollama, LM Studio or llama.cpp. On your own computer, the document stays there.

The text of the whole document is sent with every question, hidden text included. Before the first one, Excise shows where it goes and what is kept there, and asks. It asks every time while text is marked for redaction, because that text is still in the document.

Answers can be wrong, so check them against the pages they name. The conversation is not saved. A scan has no text to send.

# Fill in a form

Click a field and type. Tab goes to the next field, also on the next page. Totals, dates and amounts work themselves out in most forms; if a form has a total that will not, a message above the page says so.

Save with {key:app.save}. The form can be opened and changed again.

## The form has no fields to click

Some forms are only a picture of a form.

1. Choose **Edit > Add Text** and click where the answer goes.
2. Type. Click elsewhere on the page to finish.
3. For a tick or a cross, choose **Annotate > Stamp > Check** or **Annotate > Stamp > Cross** and click each box. Press Esc when you are done.
4. **Annotate > Stamp > Today's Date** writes the date where you click.

## Send it so the answers stay put

**File > Save Flattened Copy** writes a copy in which the answers are part of the page. This does not protect the copy; it can still be edited.

# Sign

There are two kinds of signature. If you are not sure which one is wanted, it is usually the first.

## A picture of your signature

1. Choose **Annotate > Place My Signature**.
2. The first time, draw it, type your name, or choose a picture of it.
3. Click where it goes. Drag it to move it, or drag a corner to change its size.
4. Press Enter, or click away from it, and save.

**Annotate > Place My Initials** does the same for initials. **Annotate > Signatures** is where you rename, replace or delete them. They are kept in your account on this computer and are never sent anywhere.

## A certificate signature

This proves who signed and shows if the file was changed afterwards. You need a certificate. Your organization may have installed one on your computer already, or it or a certificate company gives you a file, ending in .p12 or .pfx, and its password. You can also make one yourself, as described below.

1. Finish everything else first, because most later changes break the signature.
2. Choose **File > Sign with Certificate**.
3. Choose your certificate in the list, or choose **Choose File** and type the file's password.
4. Choose what shows on the page: your name and the date, those beside the picture of your signature, or nothing. You can add a reason and a location.
5. Click where the signature goes. Drag it to move it, or drag a corner to change its size. Then click elsewhere or press Enter.
6. Choose a name for the signed copy. The file without your signature stays as it was.

If a form has a box for the signature, click the box and choose **Sign with Certificate**, and the signature goes there.

Your computer may ask for permission to use the certificate, or for its password. That question is not from Excise, and Excise does not see your answer.

If somebody has already signed the file, yours is added and theirs stays valid. Some signers lock a file so that nobody can sign after them, and then Excise tells you who did.

## Make your own certificate

1. Choose **Tools > Certificates**, then **New Certificate**.
2. Type your name and a password, and choose where to save the file. Keep both: nobody can recover the password, and the file is your backup.
3. Choose **Save to Share** and send that file to the people who will receive your signature. It holds nothing secret.
4. Read them the fingerprint by phone or in person, so that they know the certificate is really yours.

A certificate you make is free, but no company has checked who you are. Other people's programs warn about your signature until they choose to trust you. If you sign for people who don't know you, buy a certificate from a certificate company instead.

## Fill in a form that is already signed

Fill it in and choose **File > Save**. When answers are all you changed, they are added to the file and the signatures stay valid. A signer can lock some of the answers, and those can no longer be changed.

## Check a signature you received

When you open a file signed with a certificate, a message above the page says who signed, whether the file has changed since, and whether your computer recognises who issued the certificate. **Tools > Check Certificate Signatures** shows the details, and can open the file as it was when each person signed. Excise does not look up whether a certificate was cancelled, because it would have to go online for that. Some files carry an answer from the issuer, and then the details show it. They also show the date from a timestamp service if there is one. Without one, the date comes from the signer's own computer.

Files from DocuSign and Acrobat Sign usually carry the service's own certificate, so the message says "Sealed by DocuSign" or "Sealed by Acrobat Sign". The seal shows whether the file changed after the service finished it. It does not show who signed. For that, look at DocuSign's Certificate of Completion or Acrobat Sign's Final Audit Report, which can be at the end of the file or a separate one. If the service's certificate has expired since, Excise may accept the service's own date for the seal, and the details then say so.

If you know the person, you can tell Excise to trust their certificate. Choose **Details** in the message, then **Trust**. Ask the person for the fingerprint of their certificate, by phone or in person, and compare it with the one shown. Anyone can make a certificate with somebody else's name on it, but not with the same fingerprint. **Tools > Certificates** lists everyone you trust and can remove them. There you can also trust a certificate file that somebody sent you, or your organization's own issuer.

## Open a signed .p7m file

In a file that ends in .p7m, the signature is wrapped around a document. Excise shows the PDF inside, and the message above the page says who signed. **File > Save** makes a new PDF without that signature, and the .p7m file stays as it was. Keep the .p7m file if you need the proof.

If something else than a PDF is inside, Excise says what it is and offers to save it. An encrypted message can end in .p7m too. Excise can't open that: use the mail program that has your certificate.

# Comment and mark up

- **Annotate > Highlight** marks the text you drag over. Underline and strikethrough are beside it.
- **Annotate > Sticky Note** puts a note where you click. Drag the open note's top strip to move it out of the way, or its bottom right corner to resize it. Drag its icon to move the note itself.
- **Annotate > Text Box** writes on the page itself.
- **Annotate > Arrow**, **Annotate > Square** and the other shapes are drawn by dragging.
- **Annotate > Stamp** has Approved, Draft, Confidential and others.

Press Esc to stop using a tool. To remove a comment, right-click it and choose **Delete Annotation**.

## Move and copy what you placed

With no tool in use, click a stamp, signature, text box, line or shape to select it, and drag it to move it. For an empty shape, click its edge. A locked one stays where it is.

{key:edit.cut}, {key:edit.copyText} and {key:edit.paste} work on the selected one, and on a note you clicked. Paste puts it on the page in view, also in another file, or where you right-clicked. A copied stamp, signature or shape can be pasted into other programs as a picture. Undo takes each step back.

## Add a picture

Drag a picture from a folder onto the page, and choose:

- **Add Picture Here** puts it on the page. Drag it to move it, drag a corner to change its size, and press Enter.
- **Place as Signature** does the same, and takes away the white paper around the ink.
- **Add as Watermark** draws it faintly on one page or on all of them, on top of the text or behind it.
- **Open as New Document** makes a PDF of the picture.

A watermark behind the text does not show on a scanned page, because the scan covers it.

## Read other people's comments

**View > Sidebar Panes > Comments** lists them. Click one to go to it. Below the list you can reply, or mark it accepted or completed.

## Put your name on yours

Type it in **Author name for comments** in Preferences (Settings on a Mac). Until you do, no name is saved.

# Organize pages

Select pages in the sidebar first. Hold Shift for a run of pages. With none selected, a command acts on the page you are looking at.

- **Move:** drag the small pictures, or choose **Document > Move Page To**.
- **Turn:** **Document > Rotate Page Right 90°** ({key:document.rotateRight}).
- **Remove:** **Document > Remove Page**.
- **Add:** **Document > Insert Pages** takes PDFs and pictures. You can also drop files between the small pictures.
- **Take out:** **Document > Extract Page** saves the selected pages as a new file.
- **Join files:** **Document > Combine Files into PDF**. Files attached to the documents are kept.
- **Cut into several files:** **Document > Split Document**. Files attached to the document are left out, and Excise says so. The same happens when you extract pages or insert another file's pages.
- **Number every page:** **Document > Bates Numbering**.

{key:edit.undo} takes back any of these, also after you save. Nothing changes in the file until you save.

## Crop is not remove

**Document > Crop Pages** hides the edges of a page, and anyone can bring them back. To take something out of the file, redact it.

# Redact

Redacting removes text and pictures from the file. It does not only cover them.

1. Choose **Redaction > Redaction Mode**.
2. Drag over each thing to remove. A dashed box marks it. Nothing is removed yet.
3. Look through the list of marks at the side.
4. Choose **Redaction > Apply Redactions** and pick a name for the new file.
5. Read the report. It says what was removed and anything that could not be.

Your original file is not changed. Attached files are left out of the new one unless you ask to keep them.

## Redact a name wherever it appears

1. Search for the name: {key:search.open}.
2. Choose **Redaction > Mark All for Redaction**. The list shows every place the name was found, with the words around it.
3. Go down the list with the arrow keys. The page follows. Press Space to untick a place you want to leave.
4. Look at the notes under the list. They show places to check yourself, such as pages with pictures.
5. Press **Mark**. Dashed boxes show on the pages. Nothing is removed yet.
6. Search for other spellings too, such as a first name or initials, and mark those.
7. Choose **Redaction > Apply Redactions**. The report says for each name how many were removed, and what you left.

To mark a single place, right-click it in the search results. To take marks back, use the list of pending redactions.

## Before you send it

- Open the new file and search it for a name or number you removed.
- Look at every page, scans and pictures too. Excise cannot read words in a picture, so it cannot warn you about them.
- Think about what the rest of the text gives away. "The mayor's brother" can be as clear as a name.
- The new file has no certificate signatures, because they would not match it. The original keeps them.
- Send the new file, not the original. Its name ends in _REDACTED.

## Do not use these to hide something

A black highlight, a filled shape, a crop or a stamp only covers the page. What is under it is still in the file.

# Protect and send

## Add a password

1. Choose **Document > Security**.
2. Type a password under the one needed to open the document, and type it again.
3. Choose **Apply** and pick a name for the protected copy.

Send the password separately from the file. If you lose it, nobody can open the copy, and Excise cannot get it back.

You can also say whether readers may print, copy or change the copy. Most PDF programs respect this, but it does not stop somebody who is determined. Only the password to open keeps people out.

## Make the file smaller

**Document > Reduce File Size** writes a smaller copy and shows the size before and after. Lossless keeps every page exactly as it looks.

## Check what goes along

- **File > Document Properties** shows the title and author saved in the file.
- **Tools > Audit > Review Hidden Content** checks the whole document for what it holds and does not show. See below.
- **Tools > Audit > Review Redactions** goes through every black box and shows what can still be read. See below.
- **View > Sidebar Panes > Attachments** lists files hidden inside the PDF. It is offered only when there are some. A file you save from there is marked as downloaded, so Windows or macOS may warn you before a program runs.
- **Tools > Invoice Data** shows the invoice attached to a Factur-X or ZUGFeRD file, and where the page differs. Choose it again to go back to the page. The notice names what was compared. It does not say the invoice is genuine or valid.

## Find and remove hidden content

**Tools > Audit > Review Hidden Content** opens a list in the sidebar:

- text that is covered, cut off, invisible or in the color of the page
- the searchable text of scans, and apart from it the words where the scan shows no text
- pictures that are fully transparent
- hidden form fields and annotations, and those that only print
- layers that are not shown
- content outside the visible page
- attachments, scripts and document details

Choose a line to go to its place on the page. The list includes changes you have not saved yet.

For a scan, choose **Searchable text of scans** and its line below to read the hidden words of each page, and compare them with the picture. Excise cannot tell whether words that lie on print are the printed ones. A word it lists as lying on a blank place can also be right and only out of place.

To share the document without these things:

1. Tick what to remove. What is meant for paper, and the searchable text of scans, starts without a tick.
2. Choose **Save Cleaned Copy** and give the copy a name. The document you have open does not change.
3. Read what the message says is still in the copy.

Covered text is not removed this way, because the page could look different. Choose it, then **Mark for Redaction**, and apply the redactions.

A form can stop calculating without its hidden fields or scripts, and the copy has no certificate signatures. Text inside pictures, such as a scan, is not checked. Neither is text drawn in a tiling pattern, a soft mask or a Type 3 font.

## Check what a redaction still gives away

**Tools > Audit > Review Redactions** checks the whole document and opens a list in the sidebar. It works on any PDF, also one that another program redacted.

- **Boxes and marks** lists every dark box, white box over text and redaction mark in page order, with the text that can still be read there.
- A **white box** can't be seen on the page, so its edges are drawn while the list is open.
- Text in italics with a question mark is only a guess: a word that fits the gap, or how many characters would. Nothing was read there.
- **Show recovered text in its boxes** puts the text that was read into its box on the page, on solid green. On a green page it is blue.
- **Mark boxes that have guesses** puts a tag such as "3 words fit" beside a box. The box stays black. Choose the tag, or the line in the list, to see the words and what speaks for each.
- Choose a word to try it in the box. **My Pick** and **Rule Out** mark a word in the list while the document is open. Nothing of this is saved or changes the document.
- **Not under a box** lists other text that the page does not show, such as an earlier version of the file or a comment.

Choose a line, or use **Previous** and **Next**, to go to its place on the page. In a long document, tick **Hide boxes with nothing recovered**. You can stop a check at any time.

"Nothing recovered" does not prove that a redaction is safe. Pictures under a box, and text inside pictures, are not checked. A scan with searchable text is the exception: when a word is blacked out in its picture, Excise looks for it in that text. Dark boxes that only belong to the design, such as a table heading, are listed too.

To repair a redaction, redact the original document again. If you have no original, mark the area here and apply the redactions.

# Save and print

{key:app.save} saves to the file you opened. The first time, Excise asks whether to replace the original or save a copy. If you close a changed file first, one question offers both. **File > Save As** ({key:app.saveAs}) always asks for a name.

Excise writes the opened file only when you save it. Commands that make a new file, such as extract, split, combine and apply redactions, ask for another name and do not replace the file you opened. When areas are marked, Save asks before it writes.

{key:edit.undo} undoes the last change and can go back many steps, also past a save. Save again to put the undone change in the file. Redactions you applied cannot be undone.

## If Excise stops unexpectedly

Excise keeps your unsaved changes while you work, and offers them the next time it opens, under **Unsaved work** on the start screen. **Recover** opens the document with the changes back, still unsaved. **Delete** throws them away. Work you do not recover is deleted after 14 days.

The changes stay on this computer, in a folder only your account can open, and go as soon as you save or close the document. For a document with a password they are encrypted. If the original file has changed or moved since, they cannot be put back. To keep nothing, turn off **Keep unsaved work** in Preferences.

## Print

**File > Print** ({key:document.print}) prints the document as you see it, with your changes. Anything marked for redaction is removed from the printed copy. So are scripts, attachments, document details, and fields and comments that do not print. Covered and invisible text is left out too.

You see each sheet before it prints. On Linux, choose the paper and the scaling there first; the next window has the printer, copies and pages.

**File > Print to PDF** saves the same thing as a new PDF instead of printing it. Visible text can still be searched. Bookmarks, links and attachments are not in it, and a scan loses its searchable text. To keep those, use **File > Save As**.

## Excise and the internet

Excise never goes online by itself: no accounts, no updates, nothing sent. The one part that can is the experimental assistant, which is off until you set it up. After that it goes online only when you ask it something or check its connection in Preferences. A link in a document opens in your web browser only when you click it and agree.
