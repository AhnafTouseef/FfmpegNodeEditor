using NodeEditor.Core.Documentation;
using NodeEditor.Core.Graph;
using NodeEditor.Media.Capabilities;
using Xunit;

namespace NodeEditor.Tests;

public class DocumentationTests
{
    private static readonly DocumentationCatalog Docs = DocumentationCatalog.LoadEmbedded();

    [Fact]
    public void Every_node_port_socket_setting_and_choice_is_documented()
    {
        var problems = DocumentationCoverage.Problems(Fx.Catalog, Docs);
        Assert.True(problems.Count == 0, $"{problems.Count} documentation problem(s):\n  " + string.Join("\n  ", problems));
    }

    [Fact]
    public void Entry_ids_are_unique_and_related_links_point_at_real_entries()
    {
        var dupes = Docs.All.GroupBy(e => e.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(dupes.Count == 0, "duplicate ids: " + string.Join(", ", dupes));

        var dangling = Docs.All.SelectMany(e => e.Related.Select(r => (e.Id, r))).Where(x => !Docs.Has(x.r))
            .Select(x => $"{x.Id} -> {x.r}").ToList();
        Assert.True(dangling.Count == 0, "related links to nothing: " + string.Join(", ", dangling));
    }

    [Fact]
    public void Quick_tooltips_are_short_enough_to_read_on_hover_and_every_entry_has_a_title()
    {
        var tooLong = Docs.All.Where(e => e.Quick.Length > 220).Select(e => $"{e.Id} ({e.Quick.Length} chars)").ToList();
        Assert.True(tooLong.Count == 0, "quick text over 220 characters: " + string.Join(", ", tooLong));
        var untitled = Docs.All.Where(e => string.IsNullOrWhiteSpace(e.Title)).Select(e => e.Id).ToList();
        Assert.True(untitled.Count == 0, "no title: " + string.Join(", ", untitled));
    }

    [Fact]
    public void Codec_explanations_cover_the_points_the_brief_asks_for()
    {
        var h265 = Docs.Find("choice/video-codec/libx265")!;
        Assert.NotNull(h265);
        Assert.True(h265.Performance.Count > 0, "H.265 should explain its performance cost");
        Assert.True(h265.Compatibility.Count > 0, "H.265 should explain compatibility");
        Assert.True(h265.Limitations.Count > 0);
        Assert.True(h265.Examples.Count > 0, "H.265 should say what it is typically used for");

        var pixfmt = Docs.Find("choice/pixel-format/yuv420p")!;
        Assert.True(pixfmt.Compatibility.Count > 0);
    }

    [Fact]
    public void Availability_notes_are_grounded_in_the_installed_ffmpeg_or_the_stated_target()
    {
        var caps = new FfmpegCapabilities { Version = "6.1.1", Encoders = new HashSet<string> { "libx264", "h264_nvenc" } };

        var local = new DocumentationContext { Mode = WorkflowMode.Local, Capabilities = caps };
        Assert.Contains("includes the 'libx264' encoder", DocumentationCatalog.AvailabilityNote("encoder", "libx264", local)!);
        Assert.Contains("does not include the 'libx265' encoder", DocumentationCatalog.AvailabilityNote("encoder", "libx265", local)!);
        Assert.Contains("matching GPU and driver", DocumentationCatalog.AvailabilityNote("encoder", "h264_nvenc", local)!);
        Assert.Contains("6.1.1", DocumentationCatalog.AvailabilityNote("encoder", "libx264", local)!);

        var export = new DocumentationContext { Mode = WorkflowMode.Export, Capabilities = caps };
        Assert.Contains("cannot be checked from here", DocumentationCatalog.AvailabilityNote("encoder", "libx264", export)!);

        var target = new TargetProfile { Mode = WorkflowMode.Export, AssumedEncoders = new List<string> { "libx264" } };
        var withTarget = new DocumentationContext { Mode = WorkflowMode.Export, Target = target };
        Assert.Contains("say the 'libx264' encoder is available", DocumentationCatalog.AvailabilityNote("encoder", "libx264", withTarget)!);
        Assert.Contains("do not list the 'libsvtav1' encoder", DocumentationCatalog.AvailabilityNote("encoder", "libsvtav1", withTarget)!);
    }
}
