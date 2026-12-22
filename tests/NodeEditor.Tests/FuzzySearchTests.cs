using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>The forgiving search behind "type while the Add menu is open".</summary>
public class FuzzySearchTests
{
    private static string[] Names(string query, int take = 5) => Fx.Catalog.SearchRanked(query).Take(take).Select(r => r.Item.DisplayName).ToArray();
    private static string Top(string query) => Fx.Catalog.SearchRanked(query).First().Item.DisplayName;

    [Fact]
    public void An_empty_query_lists_everything_by_name()
    {
        var all = Fx.Catalog.SearchRanked("").Select(r => r.Item.DisplayName).ToList();
        Assert.Equal(Fx.Catalog.All.Count(), all.Count);
        Assert.Equal(all.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(), all);
    }

    [Fact]
    public void The_start_of_a_name_beats_everything_else()
    {
        Assert.Equal("Trim Clip", Top("trim"));
        Assert.Equal("Math", Top("math"));
        Assert.Equal("Time Convert", Top("time conv"));
        Assert.Equal("String", Top("string"));
    }

    [Fact]
    public void Case_does_not_matter()
    {
        Assert.Equal(Names("TRIM"), Names("trim"));
        Assert.Equal(Names("tRiM"), Names("trim"));
    }

    [Fact]
    public void The_start_of_any_word_in_a_name_counts()
    {
        var hits = Names("clip", 40);
        Assert.Contains("Trim Clip", hits);
        var cl = Fx.Catalog.SearchRanked("cl").First(r => r.Item.DisplayName == "Trim Clip");
        Assert.Equal(new[] { 5, 6 }, cl.NamePositions.ToArray());            // the "Cl" of "Clip"
    }

    [Fact]
    public void Letters_in_order_find_a_name_even_with_gaps()
    {
        Assert.Contains("Concatenate Clips", Names("cnct", 5));
        Assert.Contains("Concatenate Clips", Names("concat", 3));
        Assert.Contains("Time Convert", Names("tmcnv", 5));
        Assert.Contains("Math", Names("mth", 3));
    }

    [Fact]
    public void Initials_of_the_words_in_a_name_find_it()
    {
        Assert.Contains("Time Convert", Names("tco", 8));
        Assert.Contains("Trim Clip", Names("tcl", 8));
    }

    [Fact]
    public void A_typo_or_two_still_finds_the_node()
    {
        Assert.Equal("Trim Clip", Top("tirm"));                       // two letters swapped
        Assert.Contains("Time Convert", Names("convrt", 5));          // a letter missing
        Assert.Contains("Time Convert", Names("converrt", 5));        // an extra letter
        Assert.Contains("Math", Names("maht", 3));
        Assert.Contains("Concatenate Clips", Names("concatanate", 3)); // a wrong vowel in a long word
    }

    [Fact]
    public void Keywords_group_names_and_ids_are_searched_but_rank_below_the_name()
    {
        Assert.Equal("String", Names("string", 3)[0]);   // an exact name beats the nodes that only contain the word
        Assert.Contains("String", Names("name", 12));                 // a keyword of the String node
        Assert.Contains("Time Convert", Names("timecode", 3));
        Assert.Contains("Math", Names("arithmetic", 3));
        var utilities = Fx.Catalog.SearchRanked("utilities").Select(r => r.Item.DisplayName).Take(12).ToList();
        Assert.Equal(new[] { "Find in String", "Join Strings", "Math", "Replace String", "Slice String", "Special Characters", "String", "String Length", "String to Value", "Time Convert", "Value to String", "Viewer" },
            utilities.OrderBy(n => n, StringComparer.Ordinal).ToArray());   // the group name
        var rank = Fx.Catalog.SearchRanked("trim").Select(r => r.Item.TypeId).ToList();
        Assert.Equal(ClipTrim, rank[0]);
    }

    [Fact]
    public void Every_word_must_match_something_but_not_in_the_same_place()
    {
        Assert.Equal("Time Convert", Top("convert time"));            // order does not matter
        Assert.Empty(Fx.Catalog.SearchRanked("trim zzzzzz"));         // one unmatched word rules a node out
    }

    [Fact]
    public void Nonsense_and_very_short_queries_do_not_flood_the_list()
    {
        Assert.Empty(Fx.Catalog.SearchRanked("zzzzqq"));
        Assert.Empty(Fx.Catalog.SearchRanked("xq"));                  // two letters: only word starts and substrings, never scattered letters
        Assert.True(Fx.Catalog.SearchRanked("t").Count < Fx.Catalog.All.Count());
    }

    [Fact]
    public void The_letters_that_matched_are_reported_for_highlighting()
    {
        var exact = Fx.Catalog.SearchRanked("math").First();
        Assert.Equal(new[] { 0, 1, 2, 3 }, exact.NamePositions.ToArray());
        var scattered = Fx.Catalog.SearchRanked("cnct").First(r => r.Item.DisplayName == "Concatenate Clips");
        Assert.Equal(4, scattered.NamePositions.Count);
        Assert.Equal('C', scattered.Item.DisplayName[scattered.NamePositions[0]]);
        Assert.True(scattered.NamePositions.SequenceEqual(scattered.NamePositions.OrderBy(p => p)));
    }

    [Fact]
    public void Search_never_returns_a_node_twice_and_old_callers_still_work()
    {
        var ids = Fx.Catalog.Search("clip").Select(d => d.TypeId).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Contains(ClipTrim, ids);
        Assert.Equal(Fx.Catalog.Search("clip").Select(d => d.TypeId), Fx.Catalog.SearchRanked("clip").Select(r => r.Item.TypeId));
    }
}

public class AddMenuSearchTests
{
    private static MainViewModel NewMain() => new(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), null, new AppSettings());

    [Fact]
    public void Typing_while_the_menu_is_open_turns_it_into_a_search()
    {
        var m = NewMain().AddMenu;
        m.Open(100, 100, 400, 300);
        Assert.False(m.IsSearching);
        m.Type("t"); m.Type("r"); m.Type("i"); m.Type("m");
        Assert.True(m.IsSearching);
        Assert.Equal("trim", m.Query);
        Assert.Equal("Trim Clip", m.Results[0].Item.Name);
        Assert.Equal(0, m.SelectedResult);
        Assert.Equal(new[] { 0, 1, 2, 3 }, m.Results[0].Positions.ToArray());
    }

    [Fact]
    public void Nothing_happens_when_the_menu_is_closed_and_blank_input_is_ignored()
    {
        var m = NewMain().AddMenu;
        m.Type("trim");
        Assert.False(m.IsSearching);
        m.Open(0, 0, 0, 0);
        m.Type("   "); m.Type("\t\r\n");
        Assert.False(m.IsSearching);
        m.Type("  ma"); m.Type("th");
        Assert.Equal("math", m.Query);                // leading blanks dropped
        m.Type(" "); m.Type("a");
        Assert.Equal("math a", m.Query);
    }

    [Fact]
    public void Backspace_shortens_the_search_and_back_to_nothing_returns_to_the_groups()
    {
        var m = NewMain().AddMenu;
        m.Open(0, 0, 0, 0);
        m.Type("trimx");
        Assert.Equal("Trim Clip", m.Results[0].Item.Name);
        m.Backspace();
        Assert.Equal("trim", m.Query);
        for (var i = 0; i < 4; i++) m.Backspace();
        Assert.False(m.IsSearching);
        Assert.Empty(m.Results);
        m.Backspace();                                  // nothing left to remove: harmless
        Assert.Equal("", m.Query);
        Assert.True(m.Groups.Count >= 8);
    }

    [Fact]
    public void Up_and_Down_walk_the_results_and_wrap()
    {
        var m = NewMain().AddMenu;
        m.Open(0, 0, 0, 0);
        m.Type("clip");
        Assert.True(m.Results.Count > 2);
        m.MoveDown(); Assert.Equal(1, m.SelectedResult);
        m.MoveUp(); m.MoveUp(); Assert.Equal(m.Results.Count - 1, m.SelectedResult);
        m.MoveDown(); Assert.Equal(0, m.SelectedResult);
        m.MoveRight(); m.MoveLeft();                    // the group-column keys do nothing here
        Assert.Equal(0, m.SelectedResult);
        m.MoveResultTo(2); Assert.Equal(2, m.SelectedResult);
        m.MoveResultTo(999); Assert.Equal(2, m.SelectedResult);
    }

    [Fact]
    public void Enter_adds_the_highlighted_result_where_the_menu_was_opened()
    {
        var main = NewMain();
        main.AddMenu.Open(100, 120, 400, 300);
        main.AddMenu.Type("math");
        main.AddMenu.AcceptActive();
        Assert.False(main.AddMenu.IsOpen);
        var node = main.Canvas.Nodes.Single();
        Assert.Equal(ValueNodes.MathId, node.TypeId);
        Assert.InRange(node.X + node.Width / 2, 399, 401);
        Assert.False(main.AddMenu.IsSearching);          // the next time it opens it starts fresh
    }

    [Fact]
    public void A_misspelt_search_adds_the_node_that_was_meant()
    {
        var main = NewMain();
        main.AddMenu.Open(0, 0, 0, 0);
        main.AddMenu.Type("tirm");
        main.AddMenu.MoveDown(); main.AddMenu.MoveUp();
        main.AddMenu.AcceptActive();
        Assert.Equal(ClipTrim, main.Canvas.Nodes.Single().TypeId);
    }

    [Fact]
    public void Nothing_matching_means_Enter_does_nothing_and_the_menu_stays_open()
    {
        var main = NewMain();
        main.AddMenu.Open(0, 0, 0, 0);
        main.AddMenu.Type("zzzzqq");
        Assert.Empty(main.AddMenu.Results);
        Assert.Equal(-1, main.AddMenu.SelectedResult);
        main.AddMenu.AcceptActive();
        Assert.True(main.AddMenu.IsOpen);
        Assert.Empty(main.Canvas.Nodes);
    }

    [Fact]
    public void Closing_or_reopening_forgets_the_search()
    {
        var m = NewMain().AddMenu;
        m.Open(0, 0, 0, 0); m.Type("trim"); m.Close();
        Assert.Equal("", m.Query);
        m.Open(0, 0, 0, 0); m.Type("math");
        m.Open(5, 5, 1, 1);
        Assert.Equal("", m.Query);
        Assert.False(m.IsSearching);
        Assert.Empty(m.Results);
    }

    [Fact]
    public void Saved_groups_can_be_found_too()
    {
        var main = NewMain();
        main.AddMenu.Open(0, 0, 0, 0);
        main.AddMenu.Type("zzzzqq");
        Assert.DoesNotContain(main.AddMenu.Results, r => r.Item.TypeId.StartsWith("template:"));
        Assert.All(main.AddMenu.Results, r => Assert.NotNull(r.Item.Name));
    }
}
