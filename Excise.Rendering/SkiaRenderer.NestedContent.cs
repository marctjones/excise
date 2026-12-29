using Excise.Core.Primitives;
using SkiaSharp;

namespace Excise.Rendering;

internal partial class RenderContext
{
    /// <summary>
    /// The renderer's own state around a content stream that runs inside another: a form
    /// XObject, a tiling pattern cell or a Type 3 glyph procedure. Entering starts the nested
    /// stream with no path and no pending clip; disposing gives the invoker back everything
    /// the stream changed (ISO 32000-2 §8.10.1), also when it ended early or left its
    /// <c>q</c>s open. The graphics and text state are the walker's, which
    /// <see cref="ExecuteWalkedNested"/> brackets.
    ///
    /// <para>New state that belongs to one content stream goes here and nowhere else: the
    /// three callers once kept a list each, and what one of them forgot leaked into the page
    /// (#986, #2813).</para>
    /// </summary>
    private readonly ref struct NestedContentScope
    {
        private readonly RenderContext _context;
        private readonly int _canvasSaves;
        private readonly int _savedStates;
        private readonly int _savedStatesFloor;
        private readonly int _markedContentFloor;
        private readonly bool _confinesMarkedContent;
        private readonly bool _inTextBlock;
        private readonly SKPath? _currentPath;
        private readonly bool? _pendingClipEvenOdd;
        private readonly SKPath? _pendingTextClipPath;
        private readonly bool _type3GlyphColorLocked;
        private readonly SKPath? _type3ClipCollector;
        private readonly bool _type3ClipOnlyPass;

        /// <param name="context">The context that draws the stream.</param>
        /// <param name="resources">The stream's own <c>/Resources</c>, searched before the invoker's.</param>
        /// <param name="confinesMarkedContent">Marked content ends with the stream (§14.6, #1899).</param>
        public NestedContentScope(RenderContext context, PdfDictionary? resources, bool confinesMarkedContent)
        {
            _context = context;
            _canvasSaves = context._canvas.SaveCount;
            _savedStates = context._savedStates;
            _savedStatesFloor = context._savedStatesFloor;
            _markedContentFloor = context._markedContentFloor;
            _confinesMarkedContent = confinesMarkedContent;
            _inTextBlock = context._inTextBlock;
            _currentPath = context._currentPath;
            _pendingClipEvenOdd = context._pendingClipEvenOdd;
            _pendingTextClipPath = context._pendingTextClipPath;
            _type3GlyphColorLocked = context._type3GlyphColorLocked;
            _type3ClipCollector = context._type3ClipCollector;
            _type3ClipOnlyPass = context._type3ClipOnlyPass;

            context._savedStatesFloor = context._savedStates;
            if (confinesMarkedContent)
                context._markedContentFloor = context._optionalContentVisibilityStack.Count;
            context._currentPath = null;
            context._pendingClipEvenOdd = null;
            context._pendingTextClipPath = null;
            context._canvas.Save();
            context._resourcesStack.Push(resources);
        }

        public void Dispose()
        {
            if (_confinesMarkedContent)
                _context.UnwindMarkedContentTo(_context._markedContentFloor);
            _context._markedContentFloor = _markedContentFloor;
            _context._currentPath?.Dispose();
            _context._pendingTextClipPath?.Dispose();
            _context._savedStates = _savedStates;
            _context._savedStatesFloor = _savedStatesFloor;
            _context._inTextBlock = _inTextBlock;
            _context._currentPath = _currentPath;
            _context._pendingClipEvenOdd = _pendingClipEvenOdd;
            _context._pendingTextClipPath = _pendingTextClipPath;
            _context._type3GlyphColorLocked = _type3GlyphColorLocked;
            _context._type3ClipCollector = _type3ClipCollector;
            _context._type3ClipOnlyPass = _type3ClipOnlyPass;
            _context._resourcesStack.Pop();
            _context._canvas.RestoreToCount(_canvasSaves);
        }
    }
}
