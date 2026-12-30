using Excise.Core.Document;

namespace Excise.Core.Xfa;

/// <summary>Connects this library to Excise.Core, which works without it.</summary>
public static class XfaForms
{
    /// <summary>
    /// Lets every document of this program fill in XFA forms. Call it once, when the program starts. Until then
    /// the fields of such a form can be read but take no value, because the form keeps each value twice and only
    /// this library can write the second place.
    /// </summary>
    public static void Enable() => XfaSupport.Current = new XfaFormFields();
}
