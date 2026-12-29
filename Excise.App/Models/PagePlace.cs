namespace Excise.App.Models;

/// <summary>A place that a link or a bookmark leads to, in the units of its 1-based page; a part the file does not state is null.</summary>
internal readonly record struct PagePlace(int PageNumber, double? Left, double? Top);
