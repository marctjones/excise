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

    function plain(word) {
        return String(word).toLowerCase().replace(/[\s.,;:!?'"()\u2010-\u2015-]/g, "");
    }

    function mark(page, quads) {
        doc.addAnnot({ type: "Redact", page: page, quads: quads, fillColor: color.black });
    }

    var marks = 0;
    for (var p = 0; p < doc.numPages; p++) {
        var words = [], n = doc.getPageNumWords(p);
        for (var i = 0; i < n; i++) words.push(plain(doc.getPageNthWord(p, i, true)));
        for (var t = 0; t < task.terms.length; t++) {
            var term = task.terms[t].split(" ");
            for (var j = 0; j < term.length; j++) term[j] = plain(term[j]);
            for (var at = 0; at + term.length <= n; at++) {
                var same = true;
                for (var k = 0; k < term.length && same; k++) {
                    var word = words[at + k];
                    same = word === term[k] || word === term[k].split("").reverse().join("");
                }
                if (!same) continue;
                for (k = 0; k < term.length; k++) mark(p, doc.getPageNthWordQuads(p, at + k));
                marks++;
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
