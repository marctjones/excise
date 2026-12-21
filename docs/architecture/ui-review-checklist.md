# UI review checklist

A periodic review of `Excise.App` and `Excise.Avalonia` views, for the judgment calls the
analyzers and compiled bindings cannot make (#2431). It is not a gate. File an issue for
each finding.

## Where the code goes

- [ ] Restyling an existing control is a **style** (`Styles/`); changing its parts is a
      **control template**; new behaviour with no state of its own is an **attached
      behavior**; a reusable widget with its own properties is a **custom control**. A
      `UserControl` is for composing a view, not for a reusable widget.
- [ ] A property other controls style, animate or bind into is a `StyledProperty`. A
      `DirectProperty` is for read-mostly state the control owns (a count, a list it
      builds). Neither raises events where a property change would do.
- [ ] Converters convert. A converter that decides (reads settings, counts, chooses a
      message) is view-model logic in the wrong place.

## Resources

- [ ] Colours, brushes, sizes and spacing come from `Styles/Brushes.axaml`,
      `Styles/Controls.axaml` or theme resources. No hard-coded colour or pixel size in a
      view, except a one-off layout value with a comment saying why.
- [ ] Icons come from `Styles/Icons.axaml`.

## Commands and events

- [ ] A user action reaches the view-model through a bound `ICommand`, not an event
      handler in code-behind. `PdfViewerControl` exposes a `…Command` property for each of
      its events; bind those.
- [ ] Code-behind holds only what cannot be bound: focus, pointer capture and hit testing,
      drag-and-drop, window chrome and placement, the platform menu, positioning an
      overlay from the viewer's coordinates.
- [ ] No `async void` except a true event boundary, and then it catches and reports (a
      toast) rather than letting the exception end the process (#2151). An asynchronous
      viewer event goes through `ViewerEventCommand.CreateFromTask`.

## Threads

- [ ] View-models and services reach the UI thread through `IUiThread`
      (`Excise.App/Services/Host/IUiThread.cs`), never `Dispatcher.UIThread` directly, so
      tests can run them without a dispatcher.
- [ ] Work that can take longer than a frame (rendering, extraction, saving) runs off the
      UI thread and is cancellable.

## View-model layering

- [ ] View-models reference no `Avalonia.Controls`, `Avalonia.Input` or storage types
      (the layering test, #2430). Event-argument types from `Excise.Avalonia.Controls` are
      plain data and may be a command's parameter.
- [ ] A new feature gets its own view-model or `…Actions` class with a narrow host
      interface; it is not another `MainWindowViewModel.*.cs` partial file (#2381).
