# Excise.XfaJavaScript

A small interpreter for the part of JavaScript that XFA form scripts use (#2754, #2878).
This library is only for XFA forms. `Excise.Core/Xfa/XfaScripts.JavaScript.cs` connects it to them
and decides what a script reaches; the library itself does not
open a PDF, talk to a form, or reach a file, the network or the computer.

## What it runs

The language is ECMAScript 5.1 without the parts below:

- `for`, `for in`, `while`, `do`, functions, closures and recursion.
- `var`, `if`/`else`, `switch`, `try`/`catch`/`finally`, `throw`, and every operator except `instanceof` and `delete`.
- Regular expressions, with `test`, `exec`, `match`, `search`, `replace` and `split`. In `replace` a function can give the new text.
- `Date` with all its methods but the ones that depend on the computer's language. It reads the clock and the time zone (`JsLimits.Clock`).
- Acrobat's `util.scand` and `util.printd` with numbers, as Adobe's reference describes them, when there is a host.
- The other string, array and number methods that take no function.
- `Math` without the functions whose last digit differs between operating systems, and without `random`.
- Host objects, their methods, and `new` of a host constructor.

Left out, and named when a script uses them: `toLocaleDateString` and its like, patterns that look behind or name a group, labels, `arguments`, `new` with a function of the script,
functions inside a block, methods that take a function, and everything newer than ES 5.1. Outside a function they
refuse the script before its first line. Inside one they stop it when it gets there, because
real forms keep many functions together and use few.

`JsLibrary` holds functions and variables that several scripts share. The host gives it as the value of a name.
When a call to the host is to run another script of the form, the host answers with a `JsScriptCall`: that script runs in the same
run, within the same limits, and its error ends both.
Text and numbers left in its variables stay for the next script; a list or object a script changed does not.

## What the caller gets

| `JsStatus` | Meaning |
|---|---|
| `Completed` | The script finished. `Value` is the value of its last expression statement |
| `Refused` | The script is outside the parts above or is not JavaScript. None of it ran |
| `Stopped` | The script started and did not finish: its own error, a limit, or a method the library lacks. What it did to the host before that is still done, so the caller has to undo it |

A limit or a missing method cannot be caught by the script's own `try`. Otherwise the script
would go on with a wrong answer. `JsLimits` bounds time, steps, text, objects, nesting,
rounds of each loop, and calls of each function. `JsLoopWatch` stops a loop that is back in a state it was in before. `JsOutcome.Limit` says
which bound it was. `JsPatternMatcher` counts each step of a match, so a pattern can't get around them.

`IJsHost` and `IJsObject` say which values cross to the host and back.

## Tests

`Excise.XfaJavaScript.Tests` checks the value of each script in its table against Node, runs the scripts of the
collected XFA forms when they are in `test-pdfs/`, and fails if a reach outside the process starts running.
