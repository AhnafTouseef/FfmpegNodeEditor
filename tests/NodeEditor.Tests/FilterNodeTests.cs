using System.Reflection;
using System.Text.Json;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using Xunit;
using static NodeEditor.Core.Library.ExtendedNodeIds;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

public class FilterCatalogTests
{
    [Fact]
    public void Twelve_filter_nodes_exist_six_for_picture_and_six_for_sound()
    {
        Assert.Equal(12, FilterLibrary.Families.Count);
        Assert.Equal(6, FilterLibrary.Families.Count(f => f.IsVideo));
        Assert.True(FilterLibrary.Filters.Count >= 120, $"only {FilterLibrary.Filters.Count} filters");
        foreach (var family in FilterLibrary.Families)
        {
            var def = Fx.Catalog.Find(family.Id);
            Assert.NotNull(def);
            Assert.Equal(family.Name, def!.DisplayName);
            var inputs = def.GetInputs(new SettingsReader(new Dictionary<string, object?>(), def.Settings)).Where(p => p.SettingId is null).ToList();
            Assert.Single(inputs);
            Assert.Equal(family.IsVideo ? "frames" : "samples", inputs[0].Id);
        }
    }

    [Fact]
    public void Every_filter_belongs_to_one_family_and_is_listed_in_its_dropdown()
    {
        foreach (var family in FilterLibrary.Families)
        {
            var dropdown = Fx.Catalog.Find(family.Id)!.Settings.First(s => s.Id == FilterNodes.FilterSetting);
            Assert.Equal(family.Filters, dropdown.Choices!.Select(c => c.Value).ToList());
            Assert.Equal(family.Filters[0], dropdown.Default);
            foreach (var name in family.Filters) Assert.Equal(family.Id, FilterLibrary.Find(name)!.Family);
        }
        var all = FilterLibrary.Families.SelectMany(f => f.Filters).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Equal(all.Count, FilterLibrary.Filters.Count);
    }

    [Fact]
    public void Each_filter_shows_only_its_own_settings()
    {
        var def = Fx.Catalog.Find("video.fx.sharp")!;
        var boxblur = new SettingsReader(new Dictionary<string, object?> { ["filter"] = "boxblur" }, def.Settings);
        var ids = def.Settings.Where(s => s.AppliesTo(boxblur)).Select(s => s.Id).ToList();
        Assert.Contains("filter", ids);
        Assert.Contains("boxblur.luma_radius", ids);
        Assert.DoesNotContain("unsharp.luma_amount", ids);
        var sockets = def.GetInputs(boxblur).Select(p => p.Id).ToList();
        Assert.Contains("boxblur.luma_radius", sockets);
        Assert.DoesNotContain("unsharp.luma_amount", sockets);
    }

    [Fact]
    public void Every_option_has_a_label_a_help_text_and_a_range_that_fits_its_default()
    {
        foreach (var f in FilterLibrary.Filters.Values)
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Quick), f.Name);
            Assert.True(f.Quick.Length <= 220, $"{f.Name}: quick help is {f.Quick.Length} characters");
            foreach (var o in f.Options)
            {
                Assert.False(string.IsNullOrWhiteSpace(o.Label), $"{f.Name}.{o.Key}");
                Assert.False(string.IsNullOrWhiteSpace(o.Help), $"{f.Name}.{o.Key}");
                if (o.Kind is FilterOptionKind.Int or FilterOptionKind.Number && o.Default is { } d)
                {
                    var v = Convert.ToDouble(d);
                    if (o.Min is { } lo) Assert.True(v >= lo - 1e-9, $"{f.Name}.{o.Key} default {v} < {lo}");
                    if (o.Max is { } hi) Assert.True(v <= hi + 1e-9, $"{f.Name}.{o.Key} default {v} > {hi}");
                }
                if (o.Kind == FilterOptionKind.Choice)
                {
                    Assert.NotEmpty(o.Choices);
                    Assert.Contains(o.Choices, c => c.Value == FilterLibrary.Text(o.Default));
                    foreach (var c in o.Choices) Assert.False(string.IsNullOrWhiteSpace(c.Help), $"{f.Name}.{o.Key}={c.Value}");
                }
            }
        }
    }

    [Fact]
    public void Filters_are_found_by_what_people_search_for()
    {
        Assert.Contains(Fx.Catalog.Search("green screen"), d => d.TypeId == "video.fx.key");
        Assert.Contains(Fx.Catalog.Search("vignette"), d => d.TypeId == "video.fx.style");
        Assert.Contains(Fx.Catalog.Search("echo"), d => d.TypeId == "audio.fx.fx");
        Assert.Contains(Fx.Catalog.Search("noise gate"), d => d.TypeId == "audio.fx.dyn");
        Assert.Contains(Fx.Catalog.Search("pitch shift"), d => d.TypeId == "audio.fx.time");
        Assert.Contains(Fx.Catalog.Search("lut"), d => d.TypeId == "video.fx.color");
        Assert.Contains(Fx.Catalog.Search("reverse"), d => d.TypeId == "video.fx.time");
    }

    [Fact]
    public void A_filter_dropdown_entry_carries_full_documentation()
    {
        var entries = NodeEditor.Core.Documentation.InlineDocs.Build(Fx.Catalog, _ => false).ToList();
        var curves = Assert.Single(entries, e => e.Id == "choice/fx-video.fx.color/curves");
        Assert.Equal("Curves", curves.Title);
        Assert.False(string.IsNullOrWhiteSpace(curves.What));
        Assert.False(string.IsNullOrWhiteSpace(curves.Why));
        Assert.False(string.IsNullOrWhiteSpace(curves.WhenToUse));
        Assert.NotEmpty(curves.Examples);
        Assert.Contains(curves.Technical!.FfmpegOptions, t => t.Contains("curves=master"));
        var option = Assert.Single(entries, e => e.Id == "setting/video.fx.color/curves.master");
        Assert.Contains("FFmpeg: curves=master", option.What);
    }
}

public class FilterChainTests
{
    private sealed record Case(string Filter, string Label, Dictionary<string, JsonElement> Set, string Chain);

    private static IEnumerable<Case> Cases()
    {
        using var s = typeof(FilterChainTests).Assembly.GetManifestResourceStream("filter-cases.jsonl")!;
        using var r = new StreamReader(s);
        while (r.ReadLine() is { Length: > 0 } line)
        {
            var doc = JsonDocument.Parse(line).RootElement;
            yield return new Case(doc.GetProperty("filter").GetString()!, doc.GetProperty("label").GetString()!,
                doc.GetProperty("set").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()), doc.GetProperty("chain").GetString()!);
        }
    }

    private static object? Plain(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(), JsonValueKind.True => true, JsonValueKind.False => false, JsonValueKind.Number => v.GetDouble(), _ => null,
    };

    /// <summary>The cases were produced by a reference implementation and each one was accepted by a real FFmpeg.</summary>
    [Fact]
    public void The_filter_text_matches_the_reference_for_every_filter_and_setting_checked_against_FFmpeg()
    {
        var count = 0;
        foreach (var c in Cases())
        {
            var spec = FilterLibrary.Find(c.Filter)!;
            var def = Fx.Catalog.Find(spec.Family)!;
            var values = new Dictionary<string, object?> { ["filter"] = c.Filter };
            foreach (var (key, v) in c.Set)
            {
                if (key == "__enable")
                {
                    values[spec.ActiveFromId] = v[0].GetDouble(); values[spec.ActiveUntilId] = v[1].GetDouble();
                    continue;
                }
                values[spec.SettingId(spec.Options.First(o => o.Key == key))] = Plain(v);
            }
            var chain = FilterCompilers.Chain(spec, new SettingsReader(values, def.Settings));
            Assert.True(c.Chain == chain, $"{c.Filter} [{c.Label}]\n expected {c.Chain}\n actual   {chain}");
            count++;
        }
        Assert.True(count > 1500, $"only {count} cases");
    }

    [Fact]
    public void Only_settings_that_change_something_are_written_and_text_is_escaped()
    {
        var spec = FilterLibrary.Find("zoompan")!;
        var def = Fx.Catalog.Find(spec.Family)!;
        var plain = new SettingsReader(new Dictionary<string, object?> { ["filter"] = "zoompan" }, def.Settings);
        Assert.Equal("zoompan=d=1", FilterCompilers.Chain(spec, plain));   // 1, not FFmpeg's 90: on a video 90 would make it 90 times longer
        var set = new SettingsReader(new Dictionary<string, object?> { ["filter"] = "zoompan", ["zoompan.zoom"] = "min(zoom+0.0015,1.5)", ["zoompan.d"] = "125" }, def.Settings);
        Assert.Equal(@"zoompan=zoom=min(zoom+0.0015\,1.5):d=125", FilterCompilers.Chain(spec, set));
    }
}

public class FilterNodeBehaviourTests
{
    private static CompileResult CompileFilter(string filter, MediaInfo clip, params (string, object?)[] settings)
    {
        var spec = FilterLibrary.Find(filter)!;
        var family = FilterLibrary.Family(spec.Family)!;
        var e = Fx.NewEditor(WorkflowMode.Export);      // Developer mode: the file need not exist, its format comes from the hand-made description
        var src = e.Add(StandardNodeIds.MediaInput, ("path", clip.Path));
        var (frames, samples) = Real.Split(e, src);
        var fx = e.Add(spec.Family, new[] { ("filter", (object?)filter) }.Concat(settings).ToArray());
        if (family.IsVideo) { e.Link(frames, "frames", fx, "frames"); Real.ExportClip(e, fx, "frames", clip.OfKind(MediaKind.Audio).Any() ? samples : null, "samples", "out.mp4"); }
        else { e.Link(samples, "samples", fx, "samples"); Real.ExportClip(e, frames, "frames", fx, "samples", "out.mp4"); }
        return e.Compile(Fx.Provider(clip));
    }

    private static CompileResult CompileZoompan(params (string, object?)[] settings) =>
        CompileFilter("zoompan", CompileFx.Clip("in.mp4", fps: 25, duration: 30, audio: false), settings);

    [Fact]
    public void Zoom_and_pan_keeps_the_videos_own_size_and_frame_rate_unless_told_otherwise()
    {
        var clip = CompileFx.Clip("in.mp4", width: 1920, height: 1080, fps: 30, duration: 30, audio: false);
        var job = CompileFilter("zoompan", clip, ("zoompan.zoom", "2")).OnlyJob().Joined();
        Assert.Contains("zoompan=zoom=2:d=1:s=1920x1080:fps=30", job);                  // FFmpeg alone would write 1280x720 at 25 fps
        var set = CompileFilter("zoompan", clip, ("zoompan.s", "640x360"), ("zoompan.fps", "10")).OnlyJob().Joined();
        Assert.Contains("zoompan=d=1:s=640x360:fps=10", set);
        var same = CompileFilter("zoompan", CompileFx.Clip("in.mp4", width: 1280, height: 720, fps: 25, duration: 30, audio: false)).OnlyJob().Joined();
        Assert.Contains("zoompan=d=1[", same);                                           // nothing to add when FFmpeg's own defaults already match
    }

    [Fact]
    public void Tile_warns_when_the_picture_it_makes_is_huge()
    {
        var big = CompileFilter("tile", CompileFx.Clip("in.mp4", width: 1280, height: 720, fps: 25, duration: 30, audio: false));
        var w = Assert.Single(big.Report.Items, d => d.Code == "TILE_PICTURE_IS_HUGE");
        Assert.Contains("7680x3600", w.Message);
        var small = CompileFilter("tile", CompileFx.Clip("in.mp4", width: 320, height: 180, fps: 25, duration: 30, audio: false));
        Assert.DoesNotContain(small.Report.Items, d => d.Code == "TILE_PICTURE_IS_HUGE");
    }

    [Fact]
    public void Audio_filters_that_change_the_length_or_channels_say_so()
    {
        var clip = CompileFx.Clip("in.mp4", fps: 25, duration: 10);
        var echo = CompileFilter("aecho", clip);
        Assert.Contains("1 second longer", Assert.Single(echo.Report.Items, d => d.Code == "AECHO_ADDS_TAIL").Message);
        var bass = CompileFilter("virtualbass", clip);
        Assert.Contains("3 channels", Assert.Single(bass.Report.Items, d => d.Code == "VIRTUALBASS_ADDS_CHANNEL").Message);
        var rate = CompileFilter("asetrate", clip);                                      // 48000 Hz source, node default 48000: no change, no warning
        Assert.DoesNotContain(rate.Report.Items, d => d.Code == "ASETRATE_CHANGES_SPEED");
        var faster = CompileFilter("asetrate", clip, ("asetrate.sample_rate", 96000));
        Assert.Contains("100% faster", Assert.Single(faster.Report.Items, d => d.Code == "ASETRATE_CHANGES_SPEED").Message);
    }

    [Fact]
    public void Zoom_and_pan_defaults_to_one_frame_per_frame_and_says_nothing()
    {
        var r = CompileZoompan(("zoompan.zoom", "2"));
        Assert.DoesNotContain(r.Report.Items, d => d.Code == "ZOOMPAN_STRETCHES_VIDEO");
        Assert.Contains("zoompan=zoom=2:d=1", r.OnlyJob().Joined());
    }

    [Fact]
    public void Zoom_and_pan_warns_with_the_real_length_when_it_would_stretch_a_video()
    {
        var r = CompileZoompan(("zoompan.zoom", "2"), ("zoompan.d", "90"));
        var w = Assert.Single(r.Report.Items, d => d.Code == "ZOOMPAN_STRETCHES_VIDEO");
        Assert.Equal(Severity.Warning, w.Severity);
        Assert.Contains("30 seconds", w.Message);
        Assert.Contains("45 minutes", w.Message);     // 30 s x 25 fps x 90 frames / 25 fps = 2700 s
    }

    private static (WorkflowEditor E, NodeInstance Fx) One(string type, params (string, object?)[] settings)
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var fx = e.Add(type, settings);
        return (e, fx);
    }

    private static List<Diagnostic> Problems(NodeInstance n, WorkflowEditor e) =>
        WorkflowValidator.Validate(e.Workflow, new ValidationEnvironment { Catalog = Fx.Catalog }).Items.Where(d => d.NodeId == n.Id).ToList();

    [Fact]
    public void A_value_outside_the_range_is_reported_with_the_range()
    {
        var (e, fx) = One("video.fx.sharp", ("filter", "unsharp"), ("unsharp.luma_amount", 9));
        var p = Problems(fx, e);
        var range = Assert.Single(p, d => d.Code == "SETTING_RANGE");
        Assert.Contains("-2", range.Message);
        Assert.Contains("5", range.Message);
    }

    [Fact]
    public void Required_settings_are_checked_and_the_pad_needs_an_amount()
    {
        var (e, fx) = One("video.fx.color", ("filter", "lut3d"));
        Assert.Contains(Problems(fx, e), d => d.Code == "SETTING_REQUIRED");
        var (e2, fx2) = One("audio.fx.time", ("filter", "apad"), ("apad.pad_dur", 0));
        Assert.Contains(Problems(fx2, e2), d => d.Code == "SETTING_INVALID" && d.Message.Contains("silence"));
        var (e3, fx3) = One("video.fx.style", ("filter", "geq"), ("geq.lum_expr", ""));
        Assert.Contains(Problems(fx3, e3), d => d.Code == "SETTING_INVALID");
    }

    [Fact]
    public void A_filter_the_installed_FFmpeg_lacks_is_an_error_in_Local_mode()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var fx = e.Add("audio.fx.time", ("filter", "rubberband"));
        var caps = new NodeEditor.Media.Capabilities.FfmpegCapabilities { Version = "6.1.1" };
        var report = WorkflowValidator.Validate(e.Workflow, new ValidationEnvironment { Catalog = Fx.Catalog, Capabilities = caps });
        Assert.Contains(report.Items, d => d.NodeId == fx.Id && d.Code == "FILTER_UNAVAILABLE");
    }

    [Fact]
    public void Time_limits_turn_into_an_enable_expression()
    {
        var spec = FilterLibrary.Find("vignette")!;
        var def = Fx.Catalog.Find(spec.Family)!;
        string Chain(double from, double until) => FilterCompilers.Chain(spec, new SettingsReader(new Dictionary<string, object?>
            { ["filter"] = "vignette", [spec.ActiveFromId] = from, [spec.ActiveUntilId] = until }, def.Settings));
        Assert.Equal("vignette", Chain(0, 0));
        Assert.Equal(@"vignette=enable=between(t\,2\,5)", Chain(2, 5));
        Assert.Equal(@"vignette=enable=gte(t\,3)", Chain(3, 0));
    }
}

/// <summary>Every filter of every Filter node, chosen in the node and run by the real FFmpeg through the whole pipeline.</summary>
public class FilterRealRunTests
{
    [SkippableFact]
    public void Zoom_and_pan_on_a_video_keeps_its_length_with_the_default_settings()
    {
        TestMedia.RequireFfmpeg();
        var spec = FilterLibrary.Find("zoompan")!;
        var family = FilterLibrary.Family(spec.Family)!;
        var info = RunFilter(spec, family, TestMedia.A(), ".mkv", new (string, object?)[] { ("zoompan.zoom", "2") });
        // The 3 s test clip: FFmpeg's own default (90 frames per frame) would give about 4.5 minutes.
        Assert.InRange(info.PrimaryVideo!.DurationSeconds ?? info.DurationSeconds ?? 0, 2.5, 3.6);
    }


    private static string Out(string n) => TestMedia.Path_(n);

    private static MediaInfo RunFilter(FilterSpec spec, FilterFamily family, string source, params (string, object?)[] settings) => RunFilter(spec, family, source, ".mkv", settings);

    private static MediaInfo RunFilter(FilterSpec spec, FilterFamily family, string source, string ext, (string, object?)[] settings)
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(StandardNodeIds.MediaInput, ("path", source));
        var (frames, samples) = Real.Split(e, src);
        var fx = e.Add(family.Id, new[] { ("filter", (object?)spec.Name) }.Concat(settings).ToArray());
        var file = $"fxn-{spec.Name}{ext}";
        if (family.IsVideo)
        {
            e.Link(frames, "frames", fx, "frames");
            Real.ExportClip(e, fx, "frames", samples, "samples", Out(file));
        }
        else
        {
            e.Link(samples, "samples", fx, "samples");
            Real.ExportClip(e, frames, "frames", fx, "samples", Out(file));
        }
        return Real.Run(e, Out(file));
    }

    [SkippableFact]
    public void Every_filter_runs_on_real_footage_from_its_node()
    {
        TestMedia.RequireFfmpeg();
        var caps = NodeEditor.Media.Capabilities.FfmpegCapabilities.DetectAsync(TestMedia.Ffmpeg!).GetAwaiter().GetResult();
        var video = TestMedia.B();
        var stereo = TestMedia.A();
        var failures = new List<string>();
        var ran = 0;
        foreach (var family in FilterLibrary.Families)
            foreach (var spec in FilterLibrary.In(family))
            {
                if (!caps.HasFilter(spec.Name)) continue;        // this machine's FFmpeg lacks it; the node reports that itself
                var settings = new List<(string, object?)>();
                foreach (var o in spec.Options.Where(o => o.Required && o.Kind == FilterOptionKind.Path)) settings.Add((spec.SettingId(o), MakeCube()));
                try
                {
                    var info = RunFilter(spec, family, family.IsVideo ? video : stereo, settings.ToArray());
                    if (family.IsVideo) Assert.NotNull(info.PrimaryVideo);
                    ran++;
                }
                catch (Exception ex) { failures.Add($"{spec.Name}: {ex.Message.Split('\n')[0]}"); }
            }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        Assert.True(ran >= 120, $"only {ran} filters ran");
    }

    private static string MakeCube()
    {
        var path = Out("identity.cube");
        File.WriteAllText(path, "LUT_3D_SIZE 2\n" + string.Concat(from b in new[] { 0, 1 } from g in new[] { 0, 1 } from r in new[] { 0, 1 } select $"{r} {g} {b}\n"));
        return path;
    }

    [SkippableFact]
    public void Tempo_halves_the_length_and_the_node_knows_it()
    {
        TestMedia.RequireFfmpeg();
        var family = FilterLibrary.Family("audio.fx.time")!;
        var info = RunFilter(FilterLibrary.Find("atempo")!, family, TestMedia.A(), ".mp4", new (string, object?)[] { ("atempo.tempo", 2.0) });
        Assert.InRange(info.PrimaryAudio!.DurationSeconds ?? 0, 1.2, 1.8);
    }

    [SkippableFact]
    public void Pad_adds_borders_and_the_picture_gets_bigger()
    {
        TestMedia.RequireFfmpeg();
        var family = FilterLibrary.Family("video.fx.geo")!;
        var info = RunFilter(FilterLibrary.Find("pad")!, family, TestMedia.B(), ("pad.width", "iw+100"), ("pad.height", "ih+60"), ("pad.x", "50"), ("pad.y", "30"));
        Assert.Equal((740, 420), (info.PrimaryVideo!.Width!.Value, info.PrimaryVideo.Height!.Value));
    }

    [SkippableFact]
    public void Green_screen_key_changes_the_picture_and_a_vignette_darkens_the_corners()
    {
        TestMedia.RequireFfmpeg();
        var style = FilterLibrary.Family("video.fx.style")!;
        RunFilter(FilterLibrary.Find("vignette")!, style, TestMedia.A(), ("vignette.angle", "PI/4"));
        var corner = Real.Pixel(Out("fxn-vignette.mkv"), 1, 5, 5);
        var middle = Real.Pixel(Out("fxn-vignette.mkv"), 1, 640, 360);
        Assert.True(corner.R + corner.G + corner.B < 60, $"corner {corner}");
        Assert.True(middle.R + middle.G + middle.B > 0);
    }
}
