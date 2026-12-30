using System.Runtime.CompilerServices;

namespace Excise.TestSupport;

/// <summary>
/// Switches XFA forms on in a test run, as each program does in its Main. The test projects compile this file
/// into themselves, because this project's own code may run too late.
/// </summary>
internal static class XfaAtStart
{
    [ModuleInitializer]
    internal static void Enable() => Excise.Core.Xfa.XfaForms.Enable();
}
