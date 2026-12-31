// Redacts the open file of the redaction comparison in Acrobat Pro. make_kit.py puts the list of tasks in front.
// It runs as the "Execute JavaScript" step of an action, once for each file, and finds its task by the file's name.
// Acrobat has no script call for its own "Find Text & Redact", so words are marked here, one by one, and Acrobat
// applies the marks. README.md lists the tasks to repeat by hand with Acrobat's own search.
(function (doc) {
    var task = TASKS[doc.documentFileName.replace(/\.pdf$/i, "")];
    if (!task) {
        console.println(doc.documentFileName + ": no such task");
        return;
    }

    // Lower case, without spaces and punctuation, because Acrobat cuts an address into words of its own.
    function plain(text) {
        return String(text).toLowerCase().replace(/[\s\u0021-\u002f\u003a-\u0040\u005b-\u0060\u007b-\u007e\u00a0\u00ad\u2010-\u2027]/g, "");
    }

    function mark(page, quads) {
        doc.addAnnot({ type: "Redact", page: page, quads: quads, fillColor: color.black });
    }

    // Like the search of a PDF editor: any case, and also inside a longer word. A term of several words, and one
    // under five letters, has to begin and end with a word. Whole words are marked, because Acrobat has no smaller part.
    var marks = 0;
    for (var p = 0; p < doc.numPages; p++) {
        var letters = "", owner = [], n = doc.getPageNumWords(p);
        for (var i = 0; i < n; i++) {
            var word = plain(doc.getPageNthWord(p, i, true));
            letters += word;
            for (var c = 0; c < word.length; c++) owner.push(i);
        }
        var done = {};
        for (var t = 0; t < task.terms.length; t++) {
            var term = plain(task.terms[t]), forms = [term, term.split("").reverse().join("")];
            var whole = term.length < 5 || task.terms[t].indexOf(" ") >= 0;
            for (var f = 0; f < (forms[0] === forms[1] ? 1 : 2); f++) {
                for (var at = letters.indexOf(forms[f]); term && at >= 0; at = letters.indexOf(forms[f], at + 1)) {
                    var end = at + term.length;
                    if (whole && ((at > 0 && owner[at - 1] === owner[at]) || (end < owner.length && owner[end] === owner[end - 1]))) continue;
                    for (var k = owner[at]; k <= owner[end - 1]; k++) {
                        if (!done[k]) mark(p, doc.getPageNthWordQuads(p, k));
                        done[k] = true;
                    }
                    marks++;
                }
            }
        }
    }
    for (var a = 0; a < task.areas.length; a++) {
        var r = task.areas[a].rect;     // left, bottom, right, top; a quad is upper left, upper right, lower left, lower right
        mark(task.areas[a].page - 1, [[r[0], r[3], r[2], r[3], r[0], r[1], r[2], r[1]]]);
        marks++;
    }
    var changed = marks > 0 && doc.applyRedactions({ bKeepMarks: false, bShowConfirmation: false });
    console.println(doc.documentFileName + ": " + marks + " marks, " + (changed ? "applied" : "NOT APPLIED"));
})(event.target);
