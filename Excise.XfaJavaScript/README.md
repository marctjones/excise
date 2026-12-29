# Excise.XfaJavaScript

A small interpreter for the part of JavaScript that simple XFA form scripts use (#2754).
This library is only for XFA forms. `Excise.Core/Xfa/XfaScripts.JavaScript.cs` connects it to them
and decides what a script reaches; the library itself does not
open a PDF, talk to a form, or reach a file, the network or the computer.

## What it runs

The language is ECMAScript 5.1 without the parts below:

- `var`, `if`/`else`, `switch`, `try`/`catch`/`finally`, `throw`, and every operator except `instanceof` and `delete`.
- The string, array and number methods that take no pattern and no function.
- `Math` without the functions whose last digit differs between operating systems, and without `random`.
- Host objects, their methods, and `new` of a host constructor.

Loops, functions, patterns and dates are refused and named.

## What the caller gets

| `JsStatus` | Meaning |
|---|---|
| `Completed` | The script finished. `Value` is the value of its last expression statement |
| `Refused` | The script is outside stage 1 or is not JavaScript. None of it ran |
| `Stopped` | The script started and did not finish: its own error, a limit, or a method the library lacks. What it did to the host before that is still done, so the caller has to undo it |

A limit or a missing method cannot be caught by the script's own `try`. Otherwise the script
would go on with a wrong answer. `JsLimits` bounds time, steps, text, objects and nesting.

`IJsHost` and `IJsObject` say which values cross to the host and back.

## Tests

`Excise.XfaJavaScript.Tests` checks every stage 1 value against Node, runs the scripts of the
collected XFA forms when they are in `test-pdfs/`, and fails if a loop, a function, a pattern,
a date, or a reach outside the process starts running.
