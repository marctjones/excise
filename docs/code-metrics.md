# Code metrics

The .NET SDK's code-metrics rules measure the code that ships, except the vendored `Excise.LibJpeg`:

```bash
dotnet build excise.sln --no-incremental -p:CodeMetrics=true
```

A plain build does not compute them, and a finding never fails a build. The limits are in `CodeMetricsConfig.txt`.
A finding says where to look first, not that the code must be split. A lexer or an operator table is complex
because the format is.

| Rule | Reports | Limit |
|---|---|---|
| CA1502 | cyclomatic complexity of a method | more than 25 |
| CA1505 | maintainability index of a method or type | below 20 |
| CA1506 | other types that a type or a method uses | more than 95 or 40 |

CA1501, inheritance depth, is off: it counts Avalonia's own base classes, so it reports every window and control.

`bench/run-benchmarks.sh code-metrics` compares complexity and coupling with the last recorded version, below the limits
too, and every plain benchmark run adds the same comparison to its report.

`tools/Excise.Metrics` prints more measures for every function and type, below the limits too.

## Findings on 2026-12-28

A record, not a baseline: nothing reads this list, and line numbers are left out because they move.

### Types and methods that use many other types (CA1506, 15)

| Types used | Name | File |
|---|---|---|
| 310 | `MainWindowViewModel` | `Excise.App/ViewModels/MainWindowViewModel.Annotations.cs` |
| 295 | `RenderContext` | `Excise.Rendering/SkiaRenderer.Annotations.cs` |
| 173 | `PdfViewerControl` | `Excise.Avalonia/Controls/PdfViewerControl.axaml.cs` |
| 133 | `MainWindow` | `Excise.App/Views/MainWindow.axaml.cs` |
| 132 | `SingleMainView` | `Excise.App/SingleView/SingleMainView.axaml.cs` |
| 112 | `Program` | `Excise.Cli/AutomationBatch.cs` |
| 99 | `App` | `Excise.App/App.axaml.cs` |
| 81 | `ConstructHostOwners` | `Excise.App/ViewModels/MainWindowViewModel.cs` |
| 80 | `OnFrameworkInitializationCompleted` | `Excise.App/App.axaml.cs` |
| 63 | `.ctor` | `Excise.App/ViewModels/MainWindowViewModel.cs` |
| 58 | `.ctor` | `Excise.App/Views/MainWindow.axaml.cs` |
| 51 | `ConstructEditingOwners` | `Excise.App/ViewModels/MainWindowViewModel.cs` |
| 48 | `AddExciseApplicationServices` | `Excise.App/Composition/ApplicationComposition.cs` |
| 47 | `SaveCleanedCopyAsync` | `Excise.App/ViewModels/HiddenContentPaneViewModel.cs` |
| 46 | `Create` | `Excise.Avalonia/Controls/Viewer/FormButtonFieldInput.cs` |

### Hard to maintain (CA1505, 2)

| Index | Name | File |
|---|---|---|
| 12 | `ScrubStructureTree` | `Excise.Core/Document/RemovedPageReferenceScrubber.cs` |
| 18 | `TryRegenerate` | `Excise.Core/Document/FieldAppearanceRegenerator.cs` |

### Complex methods (CA1502, 110)

| Complexity | Name | File |
|---|---|---|
| 97 | `ScrubStructureTree` | `Excise.Core/Document/RemovedPageReferenceScrubber.cs` |
| 78 | `Blocks` | `Excise.Core/Text/CopiedFormatting.cs` |
| 72 | `Execute` | `Excise.Core/ColorSpaces/PdfCalculatorFunction.cs` |
| 68 | `TryRegenerate` | `Excise.Core/Document/FieldAppearanceRegenerator.cs` |
| 67 | `PruneUndrawnXObjects` | `Excise.Core/Redaction/UndrawnXObjectPruner.cs` |
| 67 | `StartsBlock` | `Excise.Core/Text/CopiedFormatting.Paragraphs.cs` |
| 56 | `TryFormat` | `Excise.Core/Xfa/XfaNumberPicture.cs` |
| 54 | `Parse` | `Excise.Core/Forms/FormDates.cs` |
| 53 | `RemoveNamedCore` | `Excise.Core/Fonts/CffGlyphEditor.cs` |
| 51 | `Run` | `Excise.Core/Fonts/Type1GlyphEditor.cs` |
| 48 | `TryLoadEmbeddedTypeface` | `Excise.Rendering/SkiaRenderer.Text.cs` |
| 47 | `TryCreate` | `Excise.Core/Document/FieldAppearanceRegenerator.cs` |
| 46 | `Parse` | `Excise.Core/Fonts/Type1GlyphEditor.cs` |
| 45 | `ParseInlineImage` | `Excise.Core/Content/ContentStreamWalker.Parse.cs` |
| 45 | `From` | `Excise.Core/Xfa/XfaLeaf.cs` |
| 45 | `Evaluate` | `Excise.Core/Xfa/XfaSom.cs` |
| 44 | `RemoveHiddenGroupDefinitions` | `Excise.Core/Redaction/HiddenOptionalContentRemover.cs` |
| 44 | `DescribeSpotOverprintSource` | `Excise.Rendering/SkiaRenderer.SpotOverprint.cs` |
| 41 | `DecodeColorantSamples` | `Excise.Rendering/DctImageDecoder.cs` |
| 41 | `ResolveRenderFont` | `Excise.Rendering/SkiaRenderer.Text.cs` |
| 40 | `GetTypeface` | `Excise.Rendering/SkiaRenderer.Text.cs` |
| 39 | `Resolve` | `Excise.App/Services/Input/WindowShortcutResolver.cs` |
| 39 | `BlankOrDelete` | `Excise.Core/Fonts/CffGlyphEditor.cs` |
| 39 | `BlankCore` | `Excise.Core/Fonts/SfntGlyphEditor.cs` |
| 38 | `ExecuteGraphicsStateOperator` | `Excise.Core/Content/ContentStreamWalker.Operators.cs` |
| 38 | `Type2CharstringWidth` | `Excise.Core/Fonts/CffParser.cs` |
| 38 | `Build` | `Excise.Core/Xfa/XfaLayout.cs` |
| 38 | `EvaluateOrCreate` | `Excise.Core/Xfa/XfaSom.cs` |
| 37 | `RemoveCodes` | `Excise.Core/Fonts/ToUnicodeCMapEditor.cs` |
| 37 | `LinkWraps` | `Excise.Core/Redaction/PdfDocumentRedactionExtensions.cs` |
| 36 | `TableCells` | `Excise.Core/Text/CopiedFormatting.Tables.cs` |
| 36 | `Next` | `Excise.Core/Xfa/FormCalc/FormCalcLexer.cs` |
| 36 | `RepeatingSections` | `Excise.Core/Xfa/XfaDynamicFill.cs` |
| 36 | `Add` | `Excise.Core/Xfa/XfaWidgetWriter.cs` |
| 35 | `WalkType2` | `Excise.Core/Fonts/CffGlyphEditor.cs` |
| 35 | `ProcessBlock` | `Excise.Core/Redaction/GlyphRemover.cs` |
| 35 | `ScrubFormFields` | `Excise.Core/Redaction/InteractiveRedactionScrubber.cs` |
| 35 | `MarkTaggedListItems` | `Excise.Core/Text/CopiedFormatting.Lists.cs` |
| 35 | `RegisterCore` | `Excise.Core/Xfa/FormCalc/FormCalcBuiltins.cs` |
| 35 | `Layout` | `Excise.Core/Xfa/XfaText.cs` |
| 34 | `RemoveGlyphs` | `Excise.Core/Fonts/Type1GlyphEditor.cs` |
| 34 | `ScanAcroForm` | `Excise.Core/HiddenContent/CarrierTextRecovery.Forms.cs` |
| 34 | `RemoveActions` | `Excise.Core/Redaction/RedactionActionRemover.cs` |
| 34 | `Describe` | `Excise.Core/Xfa/XfaFieldMap.cs` |
| 34 | `Repair` | `Excise.Rendering/Fonts/TrueTypeLocaRepair.cs` |
| 33 | `ReadLayout` | `Excise.App/Services/TiffFile.cs` |
| 33 | `ListItemsOn` | `Excise.Core/Document/PdfStructTreeParser.cs` |
| 33 | `Parse` | `Excise.Core/Fonts/CffParser.cs` |
| 33 | `Collect` | `Excise.Core/HiddenContent/HiddenTextAudit.cs` |
| 33 | `ProvablyFree` | `Excise.Core/Redaction/AppearanceStreamRedactor.cs` |
| 33 | `RemoveHiddenSpansInForms` | `Excise.Core/Redaction/HiddenOptionalContentRemover.cs` |
| 33 | `Add` | `Excise.Core/Xfa/XfaFormFonts.cs` |
| 33 | `Paragraphs` | `Excise.Core/Xfa/XfaRichText.cs` |
| 33 | `BeginSpotOverprintPaint` | `Excise.Rendering/SkiaRenderer.SpotOverprint.cs` |
| 32 | `OnFrameworkInitializationCompleted` | `Excise.App/App.axaml.cs` |
| 32 | `Parse` | `Excise.Core/Fonts/CidFontWidths.cs` |
| 32 | `Paint` | `Excise.Core/HiddenContent/PageContentWalk.cs` |
| 32 | `Apply` | `Excise.Core/Redaction/FontGlyphCommit.cs` |
| 32 | `TryDownsample` | `Excise.Core/Operations/PdfDocumentOptimizer.cs` |
| 32 | `BaseFontName` | `Excise.Core/Xfa/XfaStyle.cs` |
| 31 | `RecomposeSlotCore` | `Excise.Avalonia/Controls/Viewer/ContinuousViewPipeline.cs` |
| 31 | `DecodeTwoDimensionalRow` | `Excise.Core/Filters/Ccitt/CcittFaxFilterDecoder.cs` |
| 31 | `DeleteCore` | `Excise.Core/Fonts/CffGlyphEditor.cs` |
| 31 | `ReadAlternative` | `Excise.Core/Xfa/XfaPicture.cs` |
| 30 | `Operand` | `Excise.Core/Forms/FieldFormula.cs` |
| 30 | `TrySplit` | `Excise.Core/Content/OperandGlyphSplitter.cs` |
| 30 | `TrySort` | `Excise.Core/Text/MarginNotes.cs` |
| 29 | `Create` | `Excise.Avalonia/Controls/Viewer/FormTextFieldInput.cs` |
| 29 | `OnKeyDown` | `Excise.Avalonia/Controls/Viewer/ViewerKeyboard.cs` |
| 29 | `ApplyExtGState` | `Excise.Core/Content/ContentStreamWalker.Glyphs.cs` |
| 29 | `ResolveLink` | `Excise.Core/Document/PdfLink.cs` |
| 29 | `ReconstructWithPositioning` | `Excise.Core/Redaction/OperationReconstructor.cs` |
| 29 | `ScanPage` | `Excise.Core/Unredact/CoveredContentRecovery.cs` |
| 29 | `Relayout` | `Excise.Core/Xfa/PdfXfaLayout.cs` |
| 28 | `Fill` | `Excise.Cli/Commands/FormMutationHandler.cs` |
| 28 | `Enumerate` | `Excise.Core/Document/PdfAttachmentGraph.cs` |
| 28 | `AddFont` | `Excise.Core/Document/PdfPage.cs` |
| 28 | `Tokenize` | `Excise.Core/Fonts/CMapTokenizer.cs` |
| 28 | `SubsetCore` | `Excise.Core/Fonts/TrueTypeSubsetter.cs` |
| 28 | `ReadLiteralString` | `Excise.Core/Parsing/PdfLexer.cs` |
| 28 | `FindWrappedCandidatesIn` | `Excise.Core/Redaction/PdfDocumentRedactionExtensions.cs` |
| 28 | `Measure` | `Excise.Core/Xfa/XfaLeaf.cs` |
| 28 | `Flatten` | `Excise.Core/Xfa/XfaWidgetWriter.cs` |
| 27 | `Arrange` | `Excise.App/SingleView/SingleMainView.axaml.cs` |
| 27 | `Apply` | `Excise.Avalonia/Controls/Viewer/FormFieldInputChrome.cs` |
| 27 | `IsOnDrawing` | `Excise.Avalonia/Controls/Viewer/ViewerAnnotationSelection.cs` |
| 27 | `ParseStringLiteral` | `Excise.Core/Content/ContentStreamWalker.Parse.cs` |
| 27 | `StateOf` | `Excise.Core/HiddenContent/PageContentWalk.cs` |
| 27 | `RedactKept` | `Excise.Core/Redaction/AttachmentCarrierScrubber.cs` |
| 27 | `ScanActions` | `Excise.Core/HiddenContent/CarrierTextRecovery.Forms.cs` |
| 27 | `RewriteOrDropAppearance` | `Excise.Core/Redaction/InteractiveRedactionScrubber.cs` |
| 27 | `FindListItems` | `Excise.Core/Text/CopiedFormatting.Lists.cs` |
| 27 | `DetachGenerated` | `Excise.Core/Xfa/XfaWidgetWriter.cs` |
| 27 | `Resolve` | `Excise.Rendering/Fonts/PdfFontResolver.cs` |
| 27 | `ExecutePathOperator` | `Excise.Rendering/SkiaRenderer.Operators.cs` |
| 27 | `TryPaintDeviceCmykBlendPath` | `Excise.Rendering/SkiaRenderer.Paths.cs` |
| 27 | `CompositeDeviceCmykGroupBitmap` | `Excise.Rendering/SkiaRenderer.XObjects.cs` |
| 27 | `Next` | `Excise.XfaJavaScript/JsLexer.cs` |
| 26 | `.ctor` | `Excise.App/Models/InvoiceSheet.cs` |
| 26 | `Sweep` | `Excise.App/Services/MacFilePanelAccessoryCleanup.cs` |
| 26 | `SignAsync` | `Excise.App/ViewModels/CertificateSigningActions.cs` |
| 26 | `RunStep` | `Excise.Avalonia/Controls/Viewer/ContinuousLookAheadScheduler.cs` |
| 26 | `ExecuteColorOperator` | `Excise.Core/Content/ContentStreamWalker.Operators.cs` |
| 26 | `BuildVisibility` | `Excise.Core/HiddenContent/CarrierTextRecovery.Visibility.cs` |
| 26 | `ExecuteSinkOperator` | `Excise.Core/Text/TextExtractor.cs` |
| 26 | `Sniff` | `Excise.Core/Xfa/XfaImage.cs` |
| 26 | `DrawUpright` | `Excise.Core/Xfa/XfaPdfWriter.cs` |
| 26 | `Write` | `Excise.Core/Xfa/XfaRepeatingInstances.cs` |
| 26 | `TryDrawProcessColorantImageWithOverprint` | `Excise.Rendering/SkiaRenderer.ImageOverprint.cs` |
| 26 | `Call` | `Excise.XfaJavaScript/JsStringMethods.cs` |
