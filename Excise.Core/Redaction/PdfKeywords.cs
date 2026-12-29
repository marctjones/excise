using System.Collections.Frozen;

namespace Excise.Core.Redaction;

/// <summary>
/// The names that PDF itself, or a common program, gives to entries and values: <c>/Contents</c>,
/// <c>/Highlight</c>, <c>/Textbox</c>. <see cref="WholeFileCheck"/> does not report one of them when it is also a
/// redacted word, because it says nothing about the document.
/// </summary>
/// <remarks>
/// A name that is missing here can cause a false alarm, never a missed leak. One added here without need hides a
/// name a person chose, so only the format's own words, and ones many files share, belong in the list.
/// </remarks>
internal static class PdfKeywords
{
    internal static bool Contains(string name) => Names.Contains(name);

    private static readonly FrozenSet<string> Names = """
        Type Subtype Catalog Pages Page Parent Kids Count Contents Resources MediaBox CropBox TrimBox BleedBox ArtBox
        Rotate Annots Annot Tabs Thumb Trans UserUnit BoxColorInfo Metadata XML Group Transparency Isolated Knockout
        StructParent StructParents LastModified PieceInfo Private Data PresSteps TemplateInstantiated AuxiliaryPages
        PageLabels Names Dests Dest ViewerPreferences PageLayout PageMode Outlines Threads OpenAction URI AcroForm
        MarkInfo Marked UserProperties Suspects Lang SpiderInfo OutputIntents OCProperties Perms Legal Requirements
        Collection NeedsRendering Extensions BaseVersion ExtensionLevel ExtensionRevision ADBE Version DSS DPartRoot
        SinglePage OneColumn TwoColumnLeft TwoColumnRight TwoPageLeft TwoPageRight UseNone UseOutlines UseThumbs
        FullScreen UseOC UseAttachments DisplayDocTitle HideToolbar HideMenubar HideWindowUI FitWindow CenterWindow
        NonFullScreenPageMode Direction ViewArea ViewClip PrintArea PrintClip PrintScaling Duplex PickTrayByPDFSize
        PrintPageRange NumCopies Enforce AppDefault Simplex DuplexFlipShortEdge DuplexFlipLongEdge
        Length Filter DecodeParms FFilter FDecodeParms ASCIIHexDecode ASCIIHex ASCII85Decode LZWDecode FlateDecode
        RunLengthDecode CCITTFaxDecode JBIG2Decode DCTDecode JPXDecode BrotliDecode Crypt Predictor Colors Columns
        BitsPerComponent EarlyChange EndOfLine EncodedByteAlign Rows EndOfBlock BlackIs1 DamagedRowsBeforeError
        JBIG2Globals ColorTransform XRef ObjStm Index Size Prev Root Info Encrypt First Extends XRefStm
        Standard SubFilter StmF StrF EFF StdCF Identity CFM AuthEvent AESV2 AESV3 AESV4 DocOpen EFOpen EncryptMetadata
        Recipients None
        Title Author Subject Keywords Creator Producer CreationDate ModDate Trapped True False Unknown Company
        SourceModified
        XObject Image Form FormType BBox Matrix Width Height ColorSpace Intent ImageMask Mask Decode Interpolate
        Alternates Alternate SMask SMaskInData Measure PtData Preview OPI Reference Watermark
        ExtGState TransferFunction HalftoneType Halftone Default BlackGeneration UndercolorRemoval Flatness Smoothness
        Background BackgroundTransition Alpha Luminosity Normal Compatible Multiply Screen Overlay Darken Lighten
        ColorDodge ColorBurn HardLight SoftLight Difference Exclusion Color Saturation Font Pattern Shading ProcSet
        Properties PDF Text ImageB ImageC ImageI
        DeviceGray DeviceRGB DeviceCMYK CalGray CalRGB CalCMYK Lab ICCBased Indexed Separation DeviceN NChannel
        DefaultGray DefaultRGB DefaultCMYK WhitePoint BlackPoint Gamma Range Domain Encode Functions Function Bounds
        FunctionType BitsPerSample Order Extend Coords ShadingType PatternType PaintType TilingType XStep YStep
        AntiAlias BitsPerCoordinate BitsPerFlag VerticesPerRow Colorants Process Components MixingHints Solidities
        PrintingOrder DotGain All Cyan Magenta Yellow Black Gray Grey Red Green Blue AbsoluteColorimetric
        RelativeColorimetric Perceptual RenderingIntent TransGs
        Type0 Type1 Type3 MMType1 TrueType OpenType Type1C CIDFontType0 CIDFontType0C CIDFontType2 BaseFont FirstChar
        LastChar Widths FontDescriptor Encoding ToUnicode FontBBox FontMatrix CharProcs Differences BaseEncoding
        WinAnsiEncoding MacRomanEncoding MacExpertEncoding StandardEncoding PDFDocEncoding DescendantFonts CIDSystemInfo
        Registry Ordering Supplement CIDToGIDMap FontName FontFamily FontStretch FontWeight Flags ItalicAngle Ascent
        Descent Leading CapHeight XHeight StemV StemH AvgWidth MaxWidth MissingWidth FontFile FontFile2 FontFile3 CharSet
        Style Panose CIDSet CMap CMapName WMode UseCMap Length1 Length2 Length3 WinCharSet Condensed Expanded
        Helv ZaDb HeBo TiRo Cour Symbol
        Rect Border AppearanceState Popup Highlight Underline Squiggly StrikeOut Strikeout Link Square Circle Polygon
        PolyLine Stamp Caret Ink FileAttachment Sound Movie Widget PrinterMark TrapNet Redact Projection RichMedia
        Subj Open State StateModel Review Accepted Rejected Cancelled Completed Unmarked QuadPoints InkList Vertices Path
        Lock Note Comment Key Help NewParagraph Paragraph Insert Approved Experimental NotApproved AsIs Expired
        NotForPublicRelease Confidential Final Sold Departmental ForComment TopSecret Draft ForPublicRelease
        FreeTextCallout FreeTextTypeWriter FreeTextTypewriter PolygonCloud PolygonDimension PolyLineDimension LineArrow
        LineDimension ClosedArrow OpenArrow Butt Diamond ROpenArrow RClosedArrow Slash InkHighlight FreeText Line
        Graph PushPin Paperclip Speaker Mic FixedPrint OverlayText Repeat Exdata Markup3D ExData
        Action GoTo GoToR GoToE GoToDp Launch Thread Hide Named SetOCGState Rendition JavaScript SubmitForm ResetForm
        ImportData NextPage PrevPage FirstPage LastPage NewWindow Next IsMap Base Target Operation PreserveRB
        XYZ Fit FitH FitV FitR FitB FitBH FitBV Win Mac Unix Print
        Fields NeedAppearances SigFlags XFA Btn Sig Opt MaxLen TopIndex Off Yes Choice1 Choice2 Choice3 Lbl Tag
        SigRef TransformMethod TransformParams DocMDP UR3 FieldMDP Include Exclude Document DocTimeStamp Reason Location
        ContactInfo ByteRange Cert Changes Prop_Build Prop_AuthTime Prop_AuthType Prop_AppBuild App Filter Date
        PreRelease NonEFontNoWarn TrustedMode REx FullSave FillIn Signature Modify Export Import Create Delete Copy
        BarcodePlaintext Online SummaryView EmbeddedFiles Adobe.PPKLite Adobe.PPKMS Certs OCSPs CRLs VRI
        StructTreeRoot StructElem IDTree ParentTree ParentTreeNextKey RoleMap ClassMap Namespaces Namespace RoleMapNS
        PronunciationLexicon ActualText Alt MCR MCID OBJR Stm StmOwn Obj Scope Headers RowSpan ColSpan Summary Short
        Part Art Article Sect Section Div BlockQuote Caption TOC TOCI NonStruct Span Quote BibEntry Bibliography Code Ruby Warichu
        Figure Formula Table THead TBody TFoot LBody DocumentFragment Aside FENote Sub Strong Artifact Header Footer Heading
        Annotation Footnote Endnote InlineShape Textbox TextBox Chart Chartsheet Dialogsheet Macrosheet Worksheet Workbook
        Slide Diagram Artwork CommentAnchor Story Title Subtitle TitleSubtitle Body Lists List DropCap Subscript Superscript Outline
        NormalParagraphStyle Hyperlink Pagination Layout Inline Block Placement Before After Start End Center Justify
        WritingMode LrTb RlTb TbRl BackgroundColor BorderColor BorderStyle BorderThickness Padding SpaceBefore SpaceAfter
        StartIndent EndIndent TextIndent TextAlign BlockAlign InlineAlign LineHeight BaselineShift TextDecorationType
        TextDecorationColor TextDecorationThickness ListNumbering Continued ContinuedList ContinuedFrom Disc Decimal
        UpperRoman LowerRoman UpperAlpha LowerAlpha Unordered Ordered Description Row Column Both Attached Top Bottom
        Left Right PrintField Role Checked Desc
        text title part section subsection subsubsection paragraph subparagraph list itemize enumerate description quote
        quotation verbatim item itemlabel itembody footnote footnotemark footnotelabel codeline float figures tables
        chapter display inline text-unit
        OCG OCGs OCMD Usage CreatorInfo Language Zoom User PageElement BaseState Intent Event Category ListMode AllPages
        VisiblePages RBGroups Locked View Design ViewState PrintState ExportState Preferred AnyOn AllOn AnyOff AllOff
        Toggle Artwork Technical Background Foreground
        OutputIntent OutputCondition OutputConditionIdentifier RegistryName DestOutputProfile GTS_PDFX GTS_PDFA1
        Filespec EmbeddedFile Params CheckSum AFRelationship Source Supplement EncryptedPayload FormData Schema
        Unspecified Nums Limits
        Illustrator InDesign AIMetaData AIPDFPrivateData ContainerVersion CreatorVersion RoundtripVersion NumBlock
        RoundTripVersion DocSettings MWFOForm DocumentID OriginalDocumentID NumberofPages PageUIDList PageWidthList
        PageTransformationMatrixList Property
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(StringComparer.Ordinal);
}
