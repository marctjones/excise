# Excise architecture

This directory explains the intended architecture: boundaries, reasons and invariants. It does
not track status.

1. [System design](system-design.md): components, dependency direction, workflows and
   cross-cutting invariants.
2. [Architecture decisions](decisions.md): durable choices and when they may be superseded.
3. [Dynamic XFA display](xfa-rendering.md): how excise lays out dynamic XFA forms as ordinary
   pages, and the redaction rule that comes with it (#1547).
4. [UI review checklist](ui-review-checklist.md): what to look at in views and view-models when
   Marc asks for a UI review (#2431).

| Question | Where to look |
|---|---|
| What should the system be? | `system-design.md` |
| Why was a boundary chosen? | `decisions.md` |
| What exists today? | The code |
| What work remains? | GitHub Issues and milestones |
| What shipped? | `CHANGELOG.md` and the GitHub releases |

Plans, priorities and status do not belong here. PDF theory belongs in the Wiki, and experiments
in Discussions. Update an existing file before adding a new one.
