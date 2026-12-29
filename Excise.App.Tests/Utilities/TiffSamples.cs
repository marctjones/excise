using System;
using System.IO;

namespace Excise.App.Tests.Utilities;

/// <summary>The TIFF files that the tests of Excise.Formats describe.</summary>
internal static class TiffSamples
{
    public static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Unit", "tiff", name);
}
