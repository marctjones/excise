namespace Excise.Repository.Tests;

/// <summary>
/// Stated limits for the ownership suite. A long file that is still one job is reported
/// against these numbers. Crossing a number is not, by itself, a reason to split.
/// </summary>
internal static class OwnershipThresholds
{
    /// <summary>Physical lines in one <c>.cs</c> file, comments included.</summary>
    public const int FileLines = 800;

    /// <summary>Declaration lines of one type, summed across its partial files.</summary>
    public const int TypeLines = 800;

    /// <summary>
    /// Lines of one method, constructor, local function, or primary-constructor type body.
    /// 120 catches the functions named on #2840–#2855, including <c>ComputeWordSpaces</c>.
    /// </summary>
    public const int FunctionLines = 120;

    /// <summary>
    /// Files that declare the same type. Five or more files are reported.
    /// A partial is navigation, not a split.
    /// </summary>
    public const int PartialFiles = 5;

    /// <summary>
    /// Distinct recorded feature areas on one type. Four or more areas is mixed ownership.
    /// Suffixes always count. Member names count only when the type is already large
    /// or spread across many partial files.
    /// </summary>
    public const int MixedFeatureAreas = 4;
}
