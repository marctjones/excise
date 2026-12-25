using System;
using System.Globalization;
using System.Runtime.InteropServices;
using Excise.App.Services.Printing;
using static Excise.App.Services.Printing.MacPdfKitInterop;

// Excise.MacPrint <file> <printer> <scaling> <paper width> <paper height> <first page> <last page> <copies>
// Paper in points. First page 0 prints all pages. Prints only to the printer named, never to another one.
if (args.Length != 8)
    return Fail("wrong arguments");
var file = args[0];
var printerName = args[1];
var scaling = Enum.Parse<PrintScalingMode>(args[2]);
var (width, height) = (Number(args[3]), Number(args[4]));
var (first, last, copies) = ((nint)Number(args[5]), (nint)Number(args[6]), (nint)Number(args[7]));

if (!TryResolveApi())
    return Fail("PDFKit is not available");

// A process that prints needs an NSApplication. This one gets no Dock icon, menu or window.
const nint noInterface = 2;
Send(SendId(Class("NSApplication"), Selector("sharedApplication")), "setActivationPolicy:", noInterface);

var printer = SendIdId(Class("NSPrinter"), Selector("printerWithName:"), NSString(printerName));
if (printer == 0)
    return Fail($"macOS does not know the printer {printerName}");

var document = OpenPdfDocument(file);
if (document == 0)
    return Fail("PDFKit cannot open the file");

// What the print sheet sets when a person chooses.
var info = CopySharedPrintInfo();
SendVoidId(info, Selector("setPrinter:"), printer);
SetPaperSize(info, width, height);
var choices = SendId(info, Selector("dictionary"));
Choose("NSPrintCopies", copies);
if (first > 0)
{
    Choose("NSPrintAllPages", 0);
    Choose("NSPrintFirstPage", first);
    Choose("NSPrintLastPage", last);
}

var operation = CreatePrintOperation(document, info, scaling, "Excise print test", showPanels: false);
if (operation == 0)
    return Fail("PDFKit made no print operation");

// Look again, because a job must not reach another printer.
var chosen = SendId(SendId(operation, Selector("printInfo")), Selector("printer"));
if (!IsSame(SendId(chosen, Selector("name")), NSString(printerName)))
    return Fail("macOS changed the printer");

return RunOperation(operation) ? 0 : Fail("the print operation failed");

static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

static int Fail(string reason)
{
    Console.Error.WriteLine(reason);
    return 1;
}

void Choose(string key, nint value) => SendVoidIdId(
    choices, Selector("setObject:forKey:"),
    SendIdId(Class("NSNumber"), Selector("numberWithInteger:"), value),
    Constant(key));

// The value of an NSString constant that AppKit exports.
static nint Constant(string name)
{
    var appKit = NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
    return Marshal.ReadIntPtr(NativeLibrary.GetExport(appKit, name));
}

static unsafe void Send(nint receiver, string selector, nint argument) =>
    ((delegate* unmanaged[Cdecl]<nint, nint, nint, byte>)MessageSend())(receiver, Selector(selector), argument);

// An NSSize is passed as two doubles on both of Apple's processors.
static unsafe void SetPaperSize(nint info, double width, double height) =>
    ((delegate* unmanaged[Cdecl]<nint, nint, double, double, void>)MessageSend())(info, Selector("setPaperSize:"), width, height);

static unsafe bool IsSame(nint text, nint other) =>
    ((delegate* unmanaged[Cdecl]<nint, nint, nint, byte>)MessageSend())(text, Selector("isEqualToString:"), other) != 0;

static unsafe bool RunOperation(nint operation) =>
    ((delegate* unmanaged[Cdecl]<nint, nint, byte>)MessageSend())(operation, Selector("runOperation")) != 0;

static nint MessageSend() => NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libobjc.A.dylib"), "objc_msgSend");
