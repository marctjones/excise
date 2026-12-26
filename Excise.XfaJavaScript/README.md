# Excise.XfaJavaScript

A small interpreter for the part of JavaScript that simple XFA form scripts use (#2754).
This library is only for XFA forms. Nothing else in Excise depends on it, and it does not
open a PDF, talk to a form, or reach a file, the network or the computer.

Stage 1 runs statements, `var`, `if`/`else`, `switch`, `try`/`catch`, expressions, host
calls, `new` of a host constructor, `Math` and a few string methods. It refuses loops,
functions, patterns and dates, and names what it refused. A refused script is not half run.

Running time, steps, string size and object count are bounded. The host may expose
objects; the library itself has none.

`Excise.XfaJavaScript.Tests` has the stage 1 conformance suite (values checked against
Node) and the check suite, which fails if a loop, a function, a pattern, a date, or
a reach outside the process starts running.

Connecting this library to forms is a later issue.
