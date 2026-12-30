using System.Runtime.CompilerServices;

namespace Excise.Native;

/// <summary>A library has no Main, so this switches XFA forms on when the calling program loads it.</summary>
internal static class XfaAtStart
{
#pragma warning disable CA2255 // The library is a whole program's worth of code, published on its own.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Enable() => Excise.Core.Xfa.XfaForms.Enable();
}
