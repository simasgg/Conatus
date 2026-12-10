using Conatus.Engine;
using Conatus.Engine.Parameters;
using Conatus.Standalone.Audio;
using Conatus.Standalone.Input;

namespace Conatus.Standalone.Developer;

/// <summary>
/// The developer panel: every parameter of <see cref="ParameterTable"/> as a
/// <see cref="ParameterRow"/>, made from the table itself, so a parameter added there has its
/// control here with nothing else written. The rows stand in columns by group on a few pages,
/// with a monitor page for what the engine is doing. Plain, and complete: the whole instrument
/// can be played and every setting reached from here before the real panel exists, and the
/// panel keeps this one behind a menu afterwards.
///
/// <para>
/// A page is built the first time it is shown, so the window opens quickly, and only the page
/// in view is polled.
/// </para>
/// </summary>
internal sealed class DeveloperPanel : UserControl
{
    // Each page is a row of columns, each column a run of groups.
    private static readonly (string Title, ParamGroup[][] Columns)[] Pages =
    [
        ("Rings and Field", [[ParamGroup.Rings], [ParamGroup.Field]]),
        ("Sound", [[ParamGroup.Voice, ParamGroup.Envelope], [ParamGroup.Reverb, ParamGroup.Output]]),
        ("Playing and Setup", [[ParamGroup.Scale, ParamGroup.Randomize], [ParamGroup.Drift, ParamGroup.Performance]]),
    ];

    // Groups the engine does not read yet: their rows work, and say so in the heading.
    private static readonly ParamGroup[] NotHeardYet = [ParamGroup.Drift, ParamGroup.Performance];

    private readonly ConatusEngine engine;
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<TabPage, ParamGroup[][]> columnsByPage = new();
    private readonly Dictionary<TabPage, List<ParameterRow>> rowsByPage = new();
    private readonly TabPage monitorPage;
    private readonly MonitorPanel monitor;

    public DeveloperPanel(ConatusEngine engine, MidiHost midi, KeyboardMidi keyboard)
    {
        this.engine = engine;
        foreach (var (title, columns) in Pages)
        {
            var page = new TabPage(title);
            columnsByPage[page] = columns;
            tabs.TabPages.Add(page);
        }

        monitor = new MonitorPanel(engine, midi, keyboard) { Dock = DockStyle.Fill };
        monitorPage = new TabPage("Monitor");
        monitorPage.Controls.Add(monitor);
        tabs.TabPages.Add(monitorPage);

        tabs.Selected += (_, e) =>
        {
            if (e.TabPage is not null)
                EnsureBuilt(e.TabPage);
        };
        Controls.Add(tabs);
        EnsureBuilt(tabs.TabPages[0]);
    }

    public MonitorPanel Monitor => monitor;

    public int PageCount => tabs.TabPages.Count;

    public void Poll()
    {
        var page = tabs.SelectedTab;
        if (page is null)
            return;

        if (page == monitorPage)
        {
            monitor.Poll();
        }
        else if (rowsByPage.TryGetValue(page, out var rows))
        {
            foreach (var row in rows)
                row.Poll();
        }
    }

    public void ShowPage(int index)
    {
        if (index < 0 || index >= tabs.TabPages.Count)
            return;

        tabs.SelectedIndex = index;
        EnsureBuilt(tabs.TabPages[index]);
    }

    /// <summary>
    /// Shows every page in turn and works each row's control (<see cref="ParameterRow.SelfTest"/>),
    /// then checks that no parameter of the table is without a row. Run it while the engine is
    /// not rendering: it moves every parameter to its ends and back.
    /// </summary>
    /// <returns>A report whose first line starts with "0 failures" when all is well.</returns>
    public string SelfTest()
    {
        var failures = new List<string>();
        var tested = new HashSet<ParamId>();
        var shown = tabs.SelectedIndex;
        for (var p = 0; p < tabs.TabPages.Count; p++)
        {
            ShowPage(p);
            if (!rowsByPage.TryGetValue(tabs.TabPages[p], out var rows))
                continue;

            foreach (var row in rows)
            {
                if (!tested.Add(row.Info.Id))
                    failures.Add($"{row.Info.Name}: has more than one row");

                if (row.SelfTest() is { } failure)
                    failures.Add(failure);
            }
        }

        foreach (var info in ParameterTable.All)
        {
            if (!tested.Contains(info.Id))
                failures.Add($"{info.Name}: has no row on any page");
        }

        ShowPage(shown);
        var lines = new List<string> { $"{failures.Count} failures: {tested.Count} of {ParameterTable.Count} parameters have a row, and each row was moved to both ends" };
        lines.AddRange(failures);

        return string.Join(Environment.NewLine, lines);
    }

    private void EnsureBuilt(TabPage page)
    {
        if (rowsByPage.ContainsKey(page) || !columnsByPage.TryGetValue(page, out var columns))
            return;

        var rows = new List<ParameterRow>();
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = true, AutoScroll = true };
        flow.SuspendLayout();
        var headerFont = new Font(Font, FontStyle.Bold);
        foreach (var column in columns)
        {
            Control? last = null;
            foreach (var group in column)
            {
                var members = ParameterTable.All.Where(info => info.Group == group).ToList();
                var note = Array.IndexOf(NotHeardYet, group) >= 0 ? "  - not heard yet" : "";
                flow.Controls.Add(new Label { Text = $"{ParameterTable.GroupName(group)}  ({members.Count}){note}", Font = headerFont, Width = ParameterRow.RowWidth, Height = 20, Margin = new Padding(4, 10, 0, 2), TextAlign = ContentAlignment.MiddleLeft });
                foreach (var info in members)
                {
                    var row = new ParameterRow(engine, info);
                    rows.Add(row);
                    flow.Controls.Add(row);
                    last = row;
                }
            }

            // The next group starts a column of its own.
            if (last is not null)
                flow.SetFlowBreak(last, true);
        }

        flow.ResumeLayout();
        page.Controls.Add(flow);
        rowsByPage[page] = rows;
    }
}
