# Excise.JavaScript

A small interpreter for the part of JavaScript that simple XFA form scripts use (#2754).
It is a library of its own: nothing else in Excise depends on it, and it does not open a
PDF, talk to a form, or reach a file, the network or the computer.

Stage 1 runs statements, `var`, `if`/`else`, `switch`, `try`/`catch`, expressions, host
calls, `new` of a host constructor, `Math` and a few string methods. It refuses loops,
functions, patterns and dates, and names what it refused. A refused script is not half run.

Running time, steps, string size and object count are bounded. The host may expose
objects; the library itself has none.

Connecting this library to forms is a later issue.
