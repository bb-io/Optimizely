using System.Net.Mime;
using Apps.Optimizely.Actions;
using Apps.Optimizely.Api;
using Apps.Optimizely.Models.Requests;
using Blackbird.Applications.Sdk.Common.Files;
using Blackbird.Filters.Transformations;
using Tests.Optimizely.Base;

namespace Tests.Optimizely;

[TestClass]
public class ActionTests : TestBase
{
    [TestMethod]
    public async Task Analyze_content_structure_returns_a_report_for_multiple_roots()
    {
        var actions = new ContentActions(InvocationContext, FileManager);
        var result = await actions.AnalyzeContentStructure(new AnalyzeContentStructureRequest
        {
            ContentIds = ["5", "30"], Locale = "en", ReferenceDiscovery = "Selected",
            ReferenceFields = ["mainContentArea"]
        });

        var report = Newtonsoft.Json.Linq.JObject.Parse(FileManager.ReadOutputAsString(result.DiscoveryReport));
        Assert.AreEqual(2, result.RootsAnalyzed);
        Assert.AreEqual(2, report["roots"]!.Count());
        Assert.AreEqual(result.DiscoveryComplete, (bool)report["summary"]!["discoveryComplete"]!);
        CollectionAssert.Contains(result.LocalizableFields, "teaserText.value");
        CollectionAssert.Contains(result.ReferenceFields, "mainContentArea");
    }

    [TestMethod]
    public async Task Search_content_filters_by_name()
    {
        var actions = new ContentActions(InvocationContext, FileManager);

        var result = await actions.SearchContent(new SearchContentRequest
        {
            RootContentId = "1",
            NameContains = "Start"
        });

        Assert.IsTrue(result.Any(item => item.Name.Contains("Start", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task Search_languages_returns_available_languages()
    {
        var actions = new LanguageActions(InvocationContext);

        var result = await actions.SearchLanguages();

        Assert.IsTrue(result.Any(item => item.Name == "en"));
        Assert.IsTrue(result.Any(item => item.Name == "sv"));
    }

    [TestMethod]
    public async Task Download_content_creates_html_file()
    {
        var actions = new ContentActions(InvocationContext, FileManager);

        var result = await actions.DownloadContent(new DownloadContentRequest
        {
            ContentId = "5",
            Locale = "en",
            LocalizableFields = ["teaserText.value", "globalNewsPageLink.value"]
        });

        var html = FileManager.ReadOutputAsString(result.Content);

        Assert.IsTrue(html.Contains("original-content-id", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(html.Contains("data-json-path=\"name\"", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(html.Contains("data-json-path=\"metaTitle.value\"", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(html.Contains("data-json-path=\"teaserText.value\"", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(html.Contains("globalNewsPageLink.value", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task Download_content_with_reference_fields_includes_reference_entries()
    {
        var actions = new ContentActions(InvocationContext, FileManager);

        var result = await actions.DownloadContent(new DownloadContentRequest
        {
            ContentId = "5",
            Locale = "en",
            LocalizableFields = ["teaserText.value", "globalNewsPageLink.value", "imageDescription.value", "heading.value", "subHeading.value", "buttonText.value", "text.value"],
            ReferenceFields = ["globalNewsPageLink", "mainContentArea.value"]
        });

        var html = FileManager.ReadOutputAsString(result.Content);

        Assert.IsTrue(html.Contains("data-blackbird-state=\"reference-entry\"", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(html.Contains("data-reference-field=\"mainContentArea\"", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task Download_content_with_sv_locale_uses_fallback_reference_source_when_field_is_empty()
    {
        var actions = new ContentActions(InvocationContext, FileManager);

        var result = await actions.DownloadContent(new DownloadContentRequest
        {
            ContentId = "5",
            Locale = "sv",
            LocalizableFields = ["heading.value", "subHeading.value", "buttonText.value", "text.value"],
            ReferenceFields = ["mainContentArea", "globalNewsPageLink"]
        });

        var html = FileManager.ReadOutputAsString(result.Content);

        Assert.IsTrue(html.Contains("data-reference-field=\"mainContentArea\"", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(html.Contains("data-content-id=\"36\"", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task Upload_content_updates_variant_from_html_file()
    {
        var actions = new ContentActions(InvocationContext, FileManager);
        var client = new Client(Creds);
        var download = await actions.DownloadContent(new DownloadContentRequest
        {
            ContentId = "2102",
            Locale = "en",
            LocalizableFields = ["teaserText.value", "globalNewsPageLink.value", "imageDescription.value", "heading.value", "subHeading.value", "buttonText.value", "text.value"],
            // ReferenceFields = ["mainContentArea.value"]
        });

        var suffix = DateTime.UtcNow.ToString("HHmmss");
        var html = FileManager.ReadOutputAsString(download.Content)
            .Replace(">Start<", $">Start SV {suffix}<", StringComparison.Ordinal)
            .Replace(">Alloy - samarbete och projektledning online<", $">Alloy title SV {suffix}<", StringComparison.Ordinal)
            .Replace(">Wherever you meet!<", $">Wherever you meet SV {suffix}<", StringComparison.Ordinal);

        FileManager.WriteInput("optimizely-upload.html", html);

        var result = await actions.UploadContent(new UploadContentRequest
        {
            Content = new FileReference { Name = "optimizely-upload.html", ContentType = MediaTypeNames.Text.Html },
            Locale = "sv"
        });

        Assert.IsTrue(result.IsSuccessful);

        var mainContent = await client.GetContentAsync("5", "sv");
        var referenceContent = await client.GetContentAsync("36", "sv");

        //Assert.AreEqual($"Start SV {suffix}", mainContent["name"]?.ToString());
        Assert.IsNotNull(mainContent["mainContentArea"]?["value"]);
        Assert.IsTrue(mainContent["mainContentArea"]?["value"]?.Any() == true);
        //Assert.AreEqual($"Wherever you meet SV {suffix}", referenceContent["heading"]?["value"]?.ToString());
    }

    [TestMethod]
    public async Task Download_and_upload_content_roundtrip_for_content_2102()
    {
        var actions = new ContentActions(InvocationContext, FileManager);
        var client = new Client(Creds);

        var download = await actions.DownloadContent(new DownloadContentRequest
        {
            ContentId = "2102",
            Locale = "en",
            LocalizableFields = ["metaTitle.value", "teaserText.value", "metaDescription.value", "metaKeywords.value"]
        });

        var guid = Guid.NewGuid().ToString("N");
        var html = FileManager.ReadOutputAsString(download.Content);

        const string metaTitleMarker = "data-json-path=\"metaTitle.value\" data-value-type=\"string\">";
        var markerIdx = html.IndexOf(metaTitleMarker, StringComparison.Ordinal);
        Assert.IsTrue(markerIdx >= 0, "metaTitle field not found in downloaded HTML");
        var fieldEnd = html.IndexOf("</div>", markerIdx + metaTitleMarker.Length, StringComparison.OrdinalIgnoreCase);
        html = html[..fieldEnd] + " " + guid + html[fieldEnd..];

        FileManager.WriteInput("roundtrip-2102.html", html);

        var result = await actions.UploadContent(new UploadContentRequest
        {
            Content = new FileReference { Name = "roundtrip-2102.html", ContentType = MediaTypeNames.Text.Html },
            Locale = "en"
        });

        Assert.IsTrue(result.IsSuccessful);

        var updatedContent = await client.GetContentAsync("2102", "en");
        Assert.IsTrue(
            updatedContent["metaTitle"]?["value"]?.ToString()?.EndsWith(" " + guid),
            $"Expected metaTitle to end with GUID '{guid}', got: {updatedContent["metaTitle"]?["value"]}");
    }

    [TestMethod]
    public async Task Upload_xliff_creates_sv_branch_for_content_2105()
    {
        var actions = new ContentActions(InvocationContext, FileManager);
        var client = new Client(Creds);

        var result = await actions.UploadContent(new UploadContentRequest
        {
            Content = new FileReference { Name = "Landing-page-2_en.html.xlf", ContentType = "application/xliff+xml" },
            Locale = "sv"
        });

        Console.WriteLine($"IsSuccessful: {result.IsSuccessful}");
        if (result.Errors?.Any() == true)
        {
            foreach (var error in result.Errors)
                Console.WriteLine($"  Error [{error.ContentId}]: {error.Message}");
        }

        Assert.IsTrue(result.IsSuccessful);

        var svContent = await client.GetContentAsync("2105", "sv");
        Assert.IsNotNull(svContent["metaTitle"]?["value"], "metaTitle should be present in sv branch");
        Assert.IsNotNull(svContent["teaserText"]?["value"], "teaserText should be present in sv branch");
        Assert.IsNotNull(svContent["metaDescription"]?["value"], "metaDescription should be present in sv branch");

        Console.WriteLine($"sv metaTitle: {svContent["metaTitle"]?["value"]}");
        Console.WriteLine($"sv teaserText: {svContent["teaserText"]?["value"]}");
    }

    [TestMethod]
    public void Valid_xliff_can_be_converted_back_to_html()
    {
        var repoRoot = Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory)!.Parent!.Parent!.Parent!.Parent!.FullName;
        var path = Path.Combine(repoRoot, "Contentful", "Tests.Contentful", "TestFiles", "Input", "The Loire Valley_en-US.html.xlf");
        var xliff = File.ReadAllText(path);

        var html = Transformation.Parse(xliff, Path.GetFileName(path)).Target().Serialize();

        Assert.IsFalse(string.IsNullOrWhiteSpace(html));
        Assert.IsTrue(html.Contains("<html", StringComparison.OrdinalIgnoreCase));
    }
}
