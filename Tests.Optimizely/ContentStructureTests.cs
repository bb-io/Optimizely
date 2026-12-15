using Apps.Optimizely.Models.Requests;
using Apps.Optimizely.Services;
using Blackbird.Applications.Sdk.Common.Exceptions;
using Newtonsoft.Json.Linq;

namespace Tests.Optimizely;

[TestClass]
public class ContentStructureTests
{
    [TestMethod]
    public async Task Untyped_content_areas_and_string_arrays_are_discovered_without_selecting_block_names()
    {
        var report = await Service(JObject.Parse(SampleData.SamplePayloads.Content),
            JObject.Parse(SampleData.SamplePayloads.ReferenceContent), JObject.Parse(SampleData.SamplePayloads.SecondReferenceContent))
            .AnalyzeAsync(new() { ContentIds = ["5"] });
        CollectionAssert.Contains(report.Summary.LocalizableFields, "metaKeywords.value");
        CollectionAssert.DoesNotContain(report.Summary.LocalizableFields, "name");
        CollectionAssert.AreEqual(new[] { "mainContentArea" }, report.Summary.FollowedReferenceFields);
        Assert.AreEqual(2, report.Summary.ReferencedItemsDownloaded);
    }

    private static JObject Item(int id, string json = "{}", string language = "en")
    {
        var item = JObject.Parse(json);
        item["contentLink"] = new JObject { ["id"] = id };
        item["language"] = new JObject { ["name"] = language };
        return item;
    }

    private static ContentStructureService Service(params JObject[] items)
    {
        var byId = items.ToDictionary(x => x["contentLink"]!["id"]!.ToString());
        return new((id, _) => Task.FromResult(byId.GetValueOrDefault(id)));
    }

    private const string Area = """
        {"area":{"propertyDataType":"PropertyContentArea","value":[{"contentLink":{"id":3}}]}}
        """;

    [TestMethod]
    public async Task Aggregates_unique_items_preserving_all_roots_links_and_rare_fields()
    {
        var items = new Dictionary<string, JObject>
        {
            ["1"] = Item(1, Area),
            ["2"] = Item(2, Area),
            ["3"] = Item(3, """
                {
                  "name":"Internal block",
                  "markers":{"propertyDataType":"PropertyContentArea","value":[{"contentLink":{"id":4}},{"contentLink":{"id":4}}]},
                  "seo":{"propertyDataType":"PropertyBlock","title":{"value":"Introducing: New models","propertyDataType":"PropertyLongString"}},
                  "empty":{"propertyDataType":"PropertyLongString","value":""},
                  "emptyArea":{"propertyDataType":"PropertyContentArea","value":[]},
                  "sku":{"value":"Readable product code"},
                  "image":{"propertyDataType":"PropertyContentReference","value":{"id":999}},
                  "number":{"propertyDataType":"PropertyNumber","value":3}
                }
                """),
            ["4"] = Item(4, """
                {
                  "content":{"propertyDataType":"PropertyXhtmlString","value":"<p>Only occurrence</p>"},
                  "back":{"propertyDataType":"PropertyContentArea","value":[{"contentLink":{"id":3}}]}
                }
                """)
        };
        var calls = new List<string>();
        var service = new ContentStructureService((id, language) =>
        {
            Assert.AreEqual("en", language);
            calls.Add(id);
            return Task.FromResult<JObject?>(items[id]);
        });
        var report = await service.AnalyzeAsync(new() { ContentIds = [" 1", "2", "1"], Locale = "en" });
        var summary = report.Summary;
        CollectionAssert.AreEquivalent(new[] { "1", "2", "3", "4" }, calls);
        CollectionAssert.AreEqual(new[] { "content.value", "empty.value", "seo.title.value" }, summary.LocalizableFields);
        CollectionAssert.AreEqual(new[] { "content.value", "seo.title.value" }, summary.PopulatedLocalizableFields);
        CollectionAssert.AreEqual(new[] { "sku.value" }, summary.FieldsToReview);
        CollectionAssert.AreEqual(new[] { "area", "back", "emptyArea", "image", "markers" }, summary.ReferenceFields);
        CollectionAssert.AreEqual(new[] { "area", "back", "markers" }, summary.FollowedReferenceFields);
        Assert.AreEqual(2, summary.RootsRequested);
        Assert.AreEqual(2, summary.RootsAnalyzed);
        Assert.AreEqual(2, summary.ReferencedItemsDownloaded);
        Assert.AreEqual(2, summary.ExcludedLinks);
        Assert.AreEqual(4, report.Links.Count(l => l.Field == "markers" && l.Depth == 2));
        Assert.AreEqual(0, report.Fields.Single(f => f.Path == "empty.value").Populated);
        Assert.AreEqual(1, report.Fields.Single(f => f.Path == "content.value").Occurrences);
        Assert.IsTrue(summary.DiscoveryComplete);
    }

    [TestMethod]
    public async Task All_mode_preserves_provider_ids_and_honors_both_exclusions()
    {
        var root = Item(1, """
            {
              "catalog":{"propertyDataType":"PropertyContentReferenceList","value":[{"id":1,"providerName":"CatalogContent"},{"id":1,"providerName":"DIGI"}]},
              "nested":{"propertyDataType":"PropertyBlock","entry":{"propertyDataType":"PropertyContentReference","value":{"id":2}}},
              "ignore":{"propertyDataType":"PropertyContentReference","value":{"id":5}}
            }
            """);
        var commerce = Item(1);
        commerce["contentLink"]!["providerName"] = "CatalogContent";
        var service = new ContentStructureService((id, _) => Task.FromResult<JObject?>(id switch
        {
            "1" => root,
            "1__CatalogContent" => commerce,
            "2" => Item(2),
            _ => throw new AssertFailedException(id)
        }));
        var report = await service.AnalyzeAsync(new()
        {
            ContentIds = ["1"], ReferenceDiscovery = "All", ExcludedProviders = ["digi"], ExcludedReferenceFields = ["ignore.value"]
        });
        Assert.IsTrue(report.Summary.DiscoveryComplete);
        Assert.AreEqual(2, report.Summary.ExcludedLinks);
        Assert.AreEqual(2, report.Summary.ReferencedItemsDownloaded);
        CollectionAssert.AreEqual(new[] { "catalog", "nested.entry" }, report.Summary.FollowedReferenceFields);
        Assert.IsTrue(report.Items.Any(i => i.Id == "1__CatalogContent"));
    }

    [TestMethod]
    public async Task Selected_mode_normalizes_paths_and_warns_about_unseen_fields()
    {
        var root = Item(1, """{"other":{"value":{"id":4}},"selected":{"value":{"id":2}}}""");
        var report = await Service(root, Item(2)).AnalyzeAsync(new()
        {
            ContentIds = ["1"], ReferenceDiscovery = "Selected", ReferenceFields = [" Selected.value ", "absent"]
        });
        Assert.AreEqual(1, report.Summary.ReferencedItemsDownloaded);
        Assert.AreEqual(1, report.Summary.ExcludedLinks);
        StringAssert.Contains(report.Summary.Warnings.Single(), "absent");
    }

    [DataTestMethod]
    [DataRow(0, 10, true)]
    [DataRow(10, 0, false)]
    public async Task Limits_mark_only_affected_roots_incomplete(int depth, int items, bool depthLimit)
    {
        var report = await Service(Item(1, Area), Item(2)).AnalyzeAsync(new()
        {
            ContentIds = ["1", "2"], MaxDepth = depth, MaxReferencedItems = items
        });
        Assert.IsFalse(report.Summary.DiscoveryComplete);
        Assert.AreEqual(depthLimit, report.Summary.DepthLimitReached);
        Assert.AreEqual(!depthLimit, report.Summary.ItemLimitReached);
        CollectionAssert.AreEqual(new[] { "1" }, report.Summary.IncompleteRootIds);
        Assert.AreEqual("3", report.Summary.SkippedReferences.Single().TargetId);
    }

    [TestMethod]
    public async Task Unavailable_roots_children_and_malformed_links_are_reported_with_context()
    {
        var root = Item(1, """
            {"area":{"propertyDataType":"PropertyContentArea","value":[null,{"contentLink":{"id":3}},{"contentLink":{"id":4}}]}}
            """);
        var report = await Service(root, Item(4)).AnalyzeAsync(new()
        {
            ContentIds = ["1", "2"], SkipUnavailableReferences = true
        });
        Assert.IsFalse(report.Summary.DiscoveryComplete);
        Assert.AreEqual(1, report.Summary.RootsAnalyzed);
        Assert.AreEqual(1, report.Summary.ReferencedItemsDownloaded);
        Assert.AreEqual(2, report.Summary.IncompleteRootIds.Length);
        CollectionAssert.AreEqual(new[] { "2" }, report.Summary.UnavailableRootIds);
        Assert.AreEqual(2, report.Summary.SkippedReferences.Length);
        Assert.IsTrue(report.Summary.SkippedReferences.Any(x => x.TargetId == "3" && x.ParentId == "1" && x.Field == "area"));
        Assert.IsTrue(report.Summary.Warnings.Any(w => w.Contains("Root content '2'")));
    }

    [TestMethod]
    public async Task Locale_fallback_keeps_text_and_marks_the_root_incomplete()
    {
        var service = new ContentStructureService((id, language) => Task.FromResult(
            id == "1" ? Item(1, Area, "sv") : language == null ? Item(3, """{"title":{"value":"Title"}}""") : null));
        var report = await service.AnalyzeAsync(new() { ContentIds = ["1"], Locale = "sv" });
        Assert.IsFalse(report.Summary.DiscoveryComplete);
        StringAssert.Contains(report.Summary.Warnings.Single(), "'en' instead of 'sv'");
        CollectionAssert.Contains(report.Summary.LocalizableFields, "title.value");
    }

    [TestMethod]
    public async Task Strict_mode_rejects_missing_items_and_skip_mode_does_not_mask_api_errors()
    {
        await Assert.ThrowsExceptionAsync<PluginApplicationException>(() => Service(Item(1, Area)).AnalyzeAsync(new() { ContentIds = ["1"] }));
        var service = new ContentStructureService((id, _) => id == "1" ? Task.FromResult<JObject?>(Item(1, Area)) : throw new PluginApplicationException("Unauthorized"));
        var ex = await Assert.ThrowsExceptionAsync<PluginApplicationException>(() => service.AnalyzeAsync(new()
        {
            ContentIds = ["1"], SkipUnavailableReferences = true
        }));
        Assert.AreEqual("Unauthorized", ex.Message);
    }

    [TestMethod]
    public async Task Invalid_controls_fail_before_fetching_content()
    {
        var service = new ContentStructureService((_, _) => throw new AssertFailedException());
        foreach (var input in new AnalyzeContentStructureRequest[]
        {
            new(), new() { ContentIds = [" "] }, new() { ContentIds = ["1"], MaxDepth = -1 },
            new() { ContentIds = ["1"], MaxReferencedItems = -1 }, new() { ContentIds = ["1"], ReferenceDiscovery = "Selected" },
            new() { ContentIds = ["1"], ReferenceDiscovery = "invalid" }
        })
            await Assert.ThrowsExceptionAsync<PluginMisconfigurationException>(() => service.AnalyzeAsync(input));
    }
}
