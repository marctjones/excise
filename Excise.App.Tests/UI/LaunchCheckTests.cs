using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Excise.App.ViewModels;

namespace Excise.App.Tests.UI;

/// <summary>The check that the release workflow runs on the installed app (#2877).</summary>
public class LaunchCheckTests
{
    [FixedAvaloniaFact]
    public async Task WithADocumentOpen_ItSaysSo_AndTheExitCodeIsZero()
    {
        var (code, result) = await RunAsync(openADocument: true);

        code.Should().Be(0);
        result.GetProperty("documentOpened").GetBoolean().Should().BeTrue();
        result.GetProperty("pages").GetInt32().Should().BePositive();
        result.GetProperty("runtimeMode").GetString().Should().Be("jit");
    }

    [FixedAvaloniaFact]
    public async Task WithoutADocument_ItFailsInsteadOfWaitingForever()
    {
        var (code, result) = await RunAsync(openADocument: false);

        code.Should().Be(1);
        result.GetProperty("documentOpened").GetBoolean().Should().BeFalse();
    }

    private static async Task<(int Code, JsonElement Result)> RunAsync(bool openADocument)
    {
        var folder = Directory.CreateTempSubdirectory("excise-launch-check").FullName;
        var vm = MainWindowViewModelTestFactory.Create();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 900 };
        window.Show();
        try
        {
            if (openADocument)
            {
                var pdf = Path.Combine(folder, "one.pdf");
                TestPdfGenerator.CreateSimpleTextPdf(pdf, "Hello");
                await vm.LoadDocumentAsync(pdf);
            }

            var file = Path.Combine(folder, "result.json");
            var code = await LaunchCheck.RunAsync(vm, file, TimeSpan.FromMilliseconds(300), NullLogger.Instance);
            return (code, JsonDocument.Parse(File.ReadAllText(file)).RootElement);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }
}
