using System.Collections.Generic;
using Avalonia.Controls;

namespace Excise.App.Localization;

/// <summary>
/// The texts that Avalonia's own controls show: the menu of a text box and of a scroll bar, and the file window it draws
/// on a Linux desktop that has none (#2947). Avalonia has them in English only, as resources that an app can replace.
/// </summary>
internal static class ToolkitTexts
{
    internal static void Apply(IResourceDictionary resources)
    {
        if (!InterfaceLanguages.IsTranslated)
            return;
        foreach (var (key, text) in Texts())
            resources[key] = text;
    }

    internal static IReadOnlyDictionary<string, string> Texts() => new Dictionary<string, string>
    {
        ["StringTextFlyoutCutText"] = Strings.Toolkit_Cut,
        ["StringTextFlyoutCopyText"] = Strings.Toolkit_Copy,
        ["StringTextFlyoutPasteText"] = Strings.Toolkit_Paste,
        ["StringManagedFileChooserFileNamePlaceholder"] = Strings.Toolkit_FileName,
        ["StringManagedFileChooserShowHiddenFilesText"] = Strings.Toolkit_ShowHiddenFiles,
        ["StringManagedFileChooserOkText"] = Strings.OK,
        ["StringManagedFileChooserCancelText"] = Strings.Cancel,
        ["StringManagedFileChooserNameColumn"] = Strings.Name,
        ["StringManagedFileChooserDateModifiedColumn"] = Strings.Toolkit_DateModified,
        ["StringManagedFileChooserTypeColumn"] = Strings.Toolkit_Type,
        ["StringManagedFileChooserSizeColumn"] = Strings.Size,
        ["StringManagedFileChooserOverwritePromptFileAlreadyExistsText"] = Strings.Toolkit_FileExists,
        ["StringManagedFileChooserOverwritePromptConfirmText"] = Strings.Replace,
        ["StringManagedFileChooserOverwritePromptCancelText"] = Strings.Cancel,
        ["StringScrollBarScrollHere"] = Strings.Toolkit_ScrollHere,
        ["StringScrollBarTop"] = Strings.Toolkit_Top,
        ["StringScrollBarBottom"] = Strings.Toolkit_Bottom,
        ["StringScrollBarPageUp"] = Strings.Toolkit_PageUp,
        ["StringScrollBarPageDown"] = Strings.Toolkit_PageDown,
        ["StringScrollBarScrollUp"] = Strings.Toolkit_ScrollUp,
        ["StringScrollBarScrollDown"] = Strings.Toolkit_ScrollDown,
        ["StringScrollBarLeftEdge"] = Strings.Toolkit_LeftEdge,
        ["StringScrollBarRightEdge"] = Strings.Toolkit_RightEdge,
        ["StringScrollBarPageLeft"] = Strings.Toolkit_PageLeft,
        ["StringScrollBarPageRight"] = Strings.Toolkit_PageRight,
        ["StringScrollBarScrollLeft"] = Strings.Toolkit_ScrollLeft,
        ["StringScrollBarScrollRight"] = Strings.Toolkit_ScrollRight,
    };
}
