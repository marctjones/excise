namespace Excise.Core.Redaction.Recovery;

/// <summary>The words of JavaScript and the names Acrobat gives scripts, to recognise what is left of one.</summary>
internal static class ScriptNames
{
    /// <summary>Words a statement cannot be read without. The ones that fit before any value, such as typeof, would mend everything.</summary>
    internal static readonly string[] Keywords =
        Words("break case catch continue default do else false finally for function if in null return switch this throw true try var while");

    private static readonly string[] OtherKeywords =
        Words("typeof void delete new instanceof with const let class debugger undefined NaN Infinity arguments prototype constructor");

    internal static readonly string[] Constructors = Words("Array Boolean Date Error Number Object RegExp String Function");

    /// <summary>Functions called without an object.</summary>
    internal static readonly string[] Functions = Words("""
        parseInt parseFloat isNaN isFinite eval escape unescape encodeURI encodeURIComponent decodeURI decodeURIComponent
        Array Boolean Date Error Number Object RegExp String Function
        getField getAnnot getAnnots calculateNow resetForm submitForm mailDoc mailForm print
        AFNumber_Format AFNumber_Keystroke AFPercent_Format AFPercent_Keystroke AFDate_Format AFDate_FormatEx AFDate_Keystroke
        AFDate_KeystrokeEx AFTime_Format AFTime_FormatEx AFTime_Keystroke AFTime_KeystrokeEx AFSpecial_Format AFSpecial_Keystroke
        AFSpecial_KeystrokeEx AFSimple AFSimple_Calculate AFRange_Validate AFMakeNumber AFMakeArrayFromList AFMergeChange
        AFParseDateEx AFExtractNums AFExactMatch AFStringReplace
        """);

    internal static readonly string[] Document = Words("""
        addAnnot addField addIcon addLink addRecipientListCryptFilter addRequirement addScript addThumbnails addWatermarkFromFile
        addWatermarkFromText addWeblinks bringToFront calculateNow closeDoc createDataObject createTemplate deletePages
        deleteSound embedDocAsDataObject encryptForRecipients encryptUsingPolicy exportAsFDF exportAsText exportAsXFDF
        exportDataObject exportXFAData extractPages flattenPages getAnnot getAnnots getDataObject getField getIcon getLegalWarnings
        getLinks getNthFieldName getNthTemplate getOCGs getOCGOrder getPageBox getPageLabel getPageNthWord getPageNthWordQuads
        getPageNumWords getPageRotation getPageTransition getPrintParams getSound getTemplate getURL gotoNamedDest importAnFDF
        importAnXFDF importDataObject importIcon importSound importTextData importXFAData insertPages mailDoc mailForm movePage
        newPage openDataObject print removeDataObject removeField removeIcon removeLinks removeRequirement removeScript removeTemplate
        removeThumbnails removeWeblinks replacePages resetForm saveAs scroll selectPageNthWord setAction setDataObjectContents
        setOCGOrder setPageAction setPageBoxes setPageLabels setPageRotations setPageTabOrder setPageTransitions spawnPageFromTemplate
        submitForm syncAnnotScan
        alternatePresentations author baseURL bookmarkRoot calculate collab creationDate creator dataObjects delay dirty disclosed
        docID documentFileName dynamicXFAForm external filesize hidden hostContainer icons info innerAppWindowRect
        innerDocWindowRect isModal keywords layout media metadata modDate mouseX mouseY noautocomplete nocache numFields numPages
        numTemplates outerAppWindowRect outerDocWindowRect pageNum pageWindowRect path permStatusReady producer requiresFullSave
        securityHandler selectedAnnots sounds spellDictionaryOrder spellLanguageOrder subject templates title URL viewState xfa
        xfaForm zoom zoomType
        """);

    private static readonly Dictionary<string, string[]> Members = new(StringComparer.Ordinal)
    {
        ["app"] = Words("""
            activeDocs calculate constants focusRect formsVersion fromPDFConverters fs fullscreen language media monitors numPlugIns
            openInPlace platform plugIns printColorProfiles printerNames runtimeHighlight runtimeHighlightColor thermometer toolbar
            toolbarHorizontal toolbarVertical user viewerType viewerVariation viewerVersion addMenuItem addSubMenu addToolButton
            alert beep beginPriv browseForDoc clearInterval clearTimeOut endPriv execDialog execMenuItem getNthPlugInName getPath
            goBack goForward hideMenuItem hideToolbarButton launchURL listMenuItems listToolbarButtons mailGetAddrs mailMsg newDoc
            newFDF openDoc openFDF popUpMenu popUpMenuEx removeToolButton response setInterval setTimeOut trustedFunction
            trustPropagatorFunction
            """),
        ["event"] = Words("""
            change changeEx commitKey fieldFull keyDown modifier name rc richChange richChangeEx richValue selEnd selStart shift
            source target targetName type value willCommit
            """),
        ["util"] = Words("crackURL iconStreamFromIcon printd printf printx scand spansToXML stringFromStream streamFromString xmlToSpans charToByte byteToChar"),
        ["console"] = Words("clear hide println show"),
        ["color"] = Words("transparent black white red green blue cyan magenta yellow dkGray gray ltGray convert equal"),
        ["global"] = Words("setPersistent subscribe"),
        ["Math"] = Words("""
            abs acos asin atan atan2 ceil cos exp floor log max min pow random round sin sqrt tan LN10 LN2 LOG10E LOG2E SQRT1_2 SQRT2
            """),
    };

    internal static readonly string[] FieldAndValue = Words("""
        browseForFileToSubmit buttonGetCaption buttonGetIcon buttonImportIcon buttonSetCaption buttonSetIcon checkThisBox clearItems
        defaultIsChecked deleteItemAt getArray getItemAt getLock insertItemAt isBoxChecked isDefaultChecked setAction setFocus setItems
        setLock signatureGetModifications signatureGetSeedValue signatureInfo signatureSetSeedValue signatureSign signatureValidate
        charAt charCodeAt concat indexOf lastIndexOf match replace search slice split substr substring toLowerCase toUpperCase
        toString valueOf join pop push reverse shift sort splice unshift hasOwnProperty exec test toFixed toExponential toPrecision
        getDate getDay getFullYear getHours getMilliseconds getMinutes getMonth getSeconds getTime getTimezoneOffset getYear setDate
        setFullYear setHours setMilliseconds setMinutes setMonth setSeconds setTime setYear toDateString toGMTString toLocaleString
        toUTCString parse fromCharCode apply call trim forEach
        resolveNode resolveNodes messageBox addItem addInstance removeInstance setInstances insertInstance moveInstance
        gotoURL exportData importData openList setItemState getSaveItem getDisplayItem boundItem execEvent execCalculate
        execInitialize execValidate recalculate absPage pageCount
        """);

    /// <summary>What a script reads or sets of a field, and of most other things.</summary>
    internal static readonly string[] FieldProperties = Words("""
        value valueAsString display readonly required hidden name type rect page fillColor textColor strokeColor borderStyle lineWidth
        textFont textSize alignment charLimit comb multiline password editable currentValueIndices exportValues defaultValue
        userName delay print length rawValue formattedValue presence access mandatory index instanceIndex count instanceManager
        parent somExpression border caption font
        """);

    /// <summary>Every name above, for an object whose kind is unknown.</summary>
    internal static readonly string[] AnyMethod = [.. Members.Values.SelectMany(names => names), .. Document, .. FieldAndValue];

    private static readonly HashSet<string> Known =
        new([.. AnyMethod, .. FieldProperties, .. Functions, .. Keywords, .. OtherKeywords, .. Members.Keys], StringComparer.Ordinal);

    /// <summary>What an object of Acrobat has; null for an object that is not one of them.</summary>
    internal static IReadOnlyCollection<string>? MembersOf(string name) => Members.GetValueOrDefault(name);

    internal static bool IsKnown(string name) => Known.Contains(name);

    private static string[] Words(string words) => words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
