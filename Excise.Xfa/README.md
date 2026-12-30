# Excise.Xfa

XFA forms: laying out dynamic forms, filling them in, and running their scripts.

A program that opens XFA forms calls `XfaForms.Enable()` once when it starts. Without it, Excise.Core shows the
fields of such a form but refuses to fill them in, because the form holds each value twice.

Its namespaces start with `Excise.Xfa`. MIT licensed. Part of the
[excise](https://github.com/marctjones/excise) project.
