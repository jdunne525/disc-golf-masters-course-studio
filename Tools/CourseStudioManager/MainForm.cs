using System.Text.Json.Nodes;

namespace DgmCourseStudioManager;

/// <summary>
/// The window. Four tabs - Installed courses, Map bundles installed, Course layouts and Import
/// new content - over a log that streams whatever a script says, with a Cancel that kills the child
/// process. Everything the buttons do goes through ImportRunner, which runs the Tools scripts; nothing
/// here converts, validates or installs by itself.
/// </summary>
public sealed class MainForm : Form
{
    readonly string _appDirectory;
    readonly ImportRunner _runner = new();
    LibraryState _state = new();

    Label _coursesLine = null!;
    Label _pluginLine = null!;
    Label _gameLine = null!;
    Label _unityLine = null!;
    Label _nodeLine = null!;
    Label _studioLine = null!;
    Label _catalogLine = null!;
    ComboBox _units = null!;
    Button _refresh = null!;
    Button _playSteam = null!;
    Button _openEditor = null!;
    Button _glideLineDemo = null!;

    /// <summary>Steam's run URL for Disc Golf Masters (Steam App ID 2819400, the appmanifest the
    /// installers read). Opening it through the shell lets Steam start the game, or focus it if
    /// it is already running.</summary>
    internal const string SteamRunUrl = "steam://run/2819400";

    /// <summary>The public GlideLine Studio demo, where a course document is made before it is imported here.</summary>
    internal const string GlideLineDemoUrl = "https://demo.glidelinestudio.com";
    Button _folders = null!;

    TabControl _tabs = null!;
    TabPage _coursesPage = null!;
    TabPage _mapsPage = null!;
    Label _coursesSummary = null!;
    TextBox _findCourse = null!;
    ComboBox _showCourses = null!;
    FlowLayoutPanel _courseRows = null!;
    RowScrollPanel _courseScroll = null!;
    readonly List<Panel> _courseRowPanels = new();
    Label _mapsSummary = null!;
    FlowLayoutPanel _mapRows = null!;
    RowScrollPanel _mapScroll = null!;
    readonly List<Panel> _mapRowPanels = new();
    /// <summary>
    /// One row of a list page: text lines stacked from the top, the button band under them, and a height that
    /// is whatever the wrapped text actually needed. Fixed lines at fixed y are what cut a long scene path
    /// off at the window's edge.
    /// </summary>
    sealed class ListRow
    {
        public Panel Panel = null!;
        public List<Label> Lines = new();
        public Panel Buttons = null!;
    }

    readonly Dictionary<Panel, ListRow> _listRows = new();
    /// <summary>The last read of the library, reused by both lists so one refresh parses the course JSON once.</summary>
    List<CourseEntry> _courses = new();
    List<MapEntry> _maps = new();

    TabPage _layoutsPage = null!;
    ComboBox _layoutCoursePick = null!;
    ComboBox _layoutVariantPick = null!;
    DataGridView _layoutTable = null!;
    TextBox _layoutName = null!;
    TextBox _layoutId = null!;
    CheckBox _layoutDefault = null!;
    Label _layoutSummary = null!;
    /// <summary>The layout variants of the course shown on the Layouts page, edited in place.</summary>
    readonly List<LayoutEdit> _layoutEdits = new();
    /// <summary>Override fields the chosen course carries that this page cannot write (map positions, yaw, offsets).</summary>
    readonly List<string> _layoutUnsupportedFields = new();
    Button _layoutSaveButton = null!;
    ComboBox _layoutHoleCount = null!;
    Button _layoutTrimButton = null!;
    /// <summary>The course whose layouts the page is editing, so a save writes the file it came from.</summary>
    CourseEntry? _layoutCourse = null;

    RadioButton _radioStudio = null!;
    RadioButton _radioPallet = null!;
    Panel _studioPanel = null!;
    Panel _palletPanel = null!;

    TextBox _documentPath = null!;
    Label _probeLine = null!;
    TextBox _courseId = null!;
    TextBox _courseName = null!;
    ComboBox _baseCourse = null!;
    TextBox _waterDrop = null!;
    Label _baseHint = null!;
    RadioButton _playBuild = null!;
    RadioButton _playOnBase = null!;
    CheckBox _includeDocumentLayouts = null!;
    TableLayoutPanel _needPanel = null!;
    Label _needIntro = null!;
    Label _baseRecommend = null!;
    TextBox _permission = null!;
    PictureBox _preview = null!;
    Button _installButton = null!;
    /// <summary>A card picture chosen from a PNG file; installed beside the course when it is installed.</summary>
    string _cardImage = "";

    DataGridView _palletCatalog = null!;
    ComboBox _scenePick = null!;
    TextBox _palletPage = null!;
    TextBox _palletId = null!;
    TextBox _palletName = null!;
    ComboBox _palletBase = null!;
    NumericUpDown _palletHoles = null!;
    Label _palletLine = null!;
    TextBox _palletPath = null!;

    TextBox _log = null!;
    Button _cancel = null!;

    StudioDocument? _document;
    ConversionDraft _draft = new();
    PalletSource? _palletSource;
    bool _busy;

    /// <summary>One line per choice, on every dropdown and button, so a choice says what it does.</summary>
    readonly ToolTip _tips = new ToolTip { AutoPopDelay = 9000, InitialDelay = 250, ReshowDelay = 120 };

    /// <summary>
    /// One prerequisite of the map build, as its block on the Import page: what the check answered and where
    /// it looked. The answer comes from LibraryState, never from a guess here.
    /// </summary>
    sealed class PrereqRow
    {
        public string Key = "";
        public Label State = null!;
        public Label Path = null!;
    }

    readonly List<PrereqRow> _prereqs = new();

    /// <summary>
    /// The game courses a port may sit its runtime layout over. The list is read from the catalog the
    /// game wrote (LibraryState.ReadBaseCatalog), never typed out here: a course the catalog does not
    /// name cannot be chosen.
    /// </summary>
    List<BaseCourse> _catalogCourses = new();

    public MainForm(string appDirectory)
    {
        _appDirectory = appDirectory;
        Text = "Course Studio Manager";
        ClientSize = new Size(1040, 760);
        MinimumSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterScreen;

        _state = LibraryState.Detect(_appDirectory);
        _runner.State = _state;
        _runner.Log = WriteLine;
        _runner.Scripts.Log = WriteLine;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 128));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 200));
        Controls.Add(root);
        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildTabs(), 0, 1);
        root.Controls.Add(BuildLog(), 0, 2);

        // Enter runs the page's one primary button; a file dropped anywhere in the window is read the
        // same way choosing it is.
        KeyPreview = true;
        AllowDrop = true;
        KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode != Keys.Enter) return;
            eventArgs.Handled = true;
            if (_radioStudio.Checked) InstallChosen();
            else if (_radioPallet.Checked) ImportPallet();
        };
        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;
        _studioPanel.AllowDrop = true;
        _studioPanel.DragEnter += OnDragEnter;
        _studioPanel.DragDrop += OnDragDrop;
        // The wheel scrolls the Courses and Maps pages. Windows gives the wheel message to the control that
        // has focus, which is rarely a row page, so the delta is aimed at the page under the cursor instead.
        WireRowScrolling(_tabs);
        WireRowScrolling(this);
        ApplyTooltips();

        // The right edge is placed when the window first has a real width, not in the constructor, and
        // again on every resize.
        Load += (_, _) => PlaceRightEdge();
        SizeChanged += (_, _) => PlaceRightEdge();

        RefreshState();
    }

    readonly List<(Control Control, int Offset)> _rightEdge = new();
    readonly List<(Control Control, int Reserve)> _stretch = new();
    readonly List<(Control Control, int Reserve)> _wrap = new();
    readonly List<(Control Control, int Reserve)> _flow = new();
    readonly List<(Control Control, int ReserveWidth, int ReserveHeight)> _fit = new();

    /// <summary>
    /// A control that belongs at its container's right edge. Its distance from that edge is what is
    /// recorded; the x is set later, when the container has its actual width. Two things were measured
    /// here with UI Automation rather than assumed: a control whose x is computed in the constructor is
    /// placed against a width the window never ends up having, and a control anchored without Left or
    /// Right is moved by half the container's width change - which pushed the Import page's Choose and
    /// Clear buttons past the window's own right edge. Everything else in these pages is anchored
    /// Top|Left and this helper does the right-edge work.
    /// </summary>
    void RightEdge(Control control, int offsetFromRight) => _rightEdge.Add((control, offsetFromRight));

    /// <summary>A box that stretches across the window, keeping this much room for what sits beside it.</summary>
    void Stretch(Control control, int reserve) => _stretch.Add((control, reserve));

    /// <summary>A wrapped label's wrap width, so a long sentence does not run past the window.</summary>
    void Wrap(Control control, int reserve) => _wrap.Add((control, reserve));

    /// <summary>
    /// A panel as wide as its page and as tall as the rows inside it: the width is pinned through the minimum
    /// and maximum size so an AutoSize panel cannot grow past the window, and the height is left to its rows.
    /// Nothing on the Import page is pinned to the right edge - an edge computed before the window has its
    /// width is what cut a credit line and a card panel in half.
    /// </summary>
    void FlowWidth(Control control, int reserve) => _flow.Add((control, reserve));

    /// <summary>A grid that fills the page between its top position and this much room left at the bottom.</summary>
    void FitTable(Control control, int reserveWidth, int reserveHeight) => _fit.Add((control, reserveWidth, reserveHeight));

    void PlaceRightEdge()
    {
        foreach (var (control, reserve) in _flow)
        {
            var width = Math.Max(420, (control.Parent?.ClientSize.Width ?? ClientSize.Width) - reserve);
            control.MinimumSize = new Size(width, 0);
            control.MaximumSize = new Size(width, 0);
        }
        foreach (var (control, offset) in _rightEdge)
            control.Location = new Point(Math.Max(0, (control.Parent?.ClientSize.Width ?? ClientSize.Width) - offset), control.Location.Y);
        foreach (var (control, reserve) in _stretch)
            control.Size = new Size(Math.Max(120, (control.Parent?.ClientSize.Width ?? ClientSize.Width) - reserve), control.Height);
        foreach (var (control, reserve) in _wrap)
            control.MaximumSize = new Size(Math.Max(200, (control.Parent?.ClientSize.Width ?? ClientSize.Width) - reserve), 0);
        foreach (var (control, reserveWidth, reserveHeight) in _fit)
            control.Size = new Size(Math.Max(300, (control.Parent?.ClientSize.Width ?? ClientSize.Width) - reserveWidth),
                Math.Max(120, (control.Parent?.ClientSize.Height ?? 760) - reserveHeight));
        SizeRowPages();
    }

    /// <summary>
    /// The Courses and Maps pages scroll. Their rows sit in a panel inside an AutoScroll panel, and the
    /// page's own height is the sum of the rows - docked rows inside a layout row are cut off at that row's
    /// height and give nobody a way down, which is what a person hit with twelve courses and three maps.
    /// The width is the scroll panel's client width with room for its vertical bar left out, so a page that
    /// grows a scrollbar never grows a horizontal one too.
    /// </summary>
    void SizeRowPages()
    {
        foreach (var (flow, rows, scroll) in new[]
        {
            (_courseRows, _courseRowPanels, _courseScroll),
            (_mapRows, _mapRowPanels, _mapScroll),
        })
        {
            if (flow is null || scroll is null) return;
            var width = Math.Max(320, scroll.ClientSize.Width - scroll.Padding.Horizontal - 24);
            flow.Width = width;
            var height = flow.Padding.Vertical;
            foreach (var row in rows)
            {
                row.Width = width;
                LayoutListRow(row, width);
                height += row.Height + row.Margin.Vertical;
            }
            flow.Height = Math.Max(1, height);
        }
    }

    /// <summary>
    /// The wheel scrolls whichever row page the cursor is over. Windows hands WM_MOUSEWHEEL to the control
    /// that has focus, and that control is a tab strip, a label or nothing at all - so the delta is taken
    /// here, on the tab control and on the window, and aimed at the page under the cursor by hit test.
    /// </summary>
    void ScrollRowAtCursor(int wheelDelta)
    {
        var cursor = Cursor.Position;
        foreach (var scroll in new[] { _courseScroll, _mapScroll })
        {
            if (scroll is not null && scroll.Visible && scroll.HoldsScreenPoint(cursor))
            {
                scroll.ScrollWheel(wheelDelta);
                return;
            }
        }
    }

    /// <summary>Wheel over a row page scrolls it; the page also takes focus so arrow keys scroll it too.</summary>
    void WireRowScrolling(Control host)
    {
        host.MouseWheel += (_, e) => ScrollRowAtCursor(e.Delta);
        if (host is TabControl tabs)
            tabs.Selected += (_, e) => FocusRowPage(e.TabPage);
    }

    void FocusRowPage(TabPage page)
    {
        if (page is null) return;
        var scroll = ReferenceEquals(page, _coursesPage) ? _courseScroll : ReferenceEquals(page, _mapsPage) ? _mapScroll : null;
        if (scroll is not null) scroll.Focus();
    }

    /// <summary>The row page of the tab now open, or nothing when the Import tab is open.</summary>
    RowScrollPanel ActiveRowPage()
    {
        if (ReferenceEquals(_tabs?.SelectedTab, _coursesPage)) return _courseScroll;
        if (ReferenceEquals(_tabs?.SelectedTab, _mapsPage)) return _mapScroll;
        return null;
    }

    /// <summary>
    /// Which page and rows belong to the tab now open. The tab page's own children hold a layout panel,
    /// and the scroll panel sits inside that, so a Contains test on the page never finds it - the pages are
    /// compared by identity instead.
    /// </summary>
    List<Panel> SelectedRows()
    {
        var selected = _tabs?.SelectedTab;
        if (ReferenceEquals(selected, _coursesPage)) return _courseRowPanels;
        if (ReferenceEquals(selected, _mapsPage)) return _mapRowPanels;
        return new List<Panel>();
    }

    FlowLayoutPanel? ActiveRowFlow()
    {
        var selected = _tabs?.SelectedTab;
        if (ReferenceEquals(selected, _coursesPage)) return _courseRows;
        if (ReferenceEquals(selected, _mapsPage)) return _mapRows;
        return null;
    }

    // Test seams. The scroll offset is not visible to UI Automation, so the self test reads the page
    // directly: how tall its rows are, how tall the page is, and where the content sits.
    internal int ActiveRowScrollOffsetY => ActiveRowPage()?.AutoScrollPosition.Y ?? 0;
    internal int ActiveRowContentHeight => ActiveRowFlow()?.Height ?? 0;
    internal int ActiveRowPageHeight => ActiveRowPage()?.ClientSize.Height ?? 0;

    /// <summary>How many rows the tab now open holds.</summary>
    internal int ActiveRowCount => SelectedRows().Count;

    /// <summary>Open one of the tabs by name, so a test can ask about a page without a window being shown.</summary>
    internal bool SelectTab(string name)
    {
        // Tab texts carry their purpose ("Installed courses", "Course layouts"), so a test and a keyboard
        // search match the label's start rather than the whole string - which means the search has to begin
        // with the caption's first word, not with a word that comes later in it.
        // match the leading word rather than the whole label.
        foreach (TabPage page in _tabs.TabPages)
            if (page.Text.StartsWith(name, StringComparison.OrdinalIgnoreCase))
            {
                _tabs.SelectedTab = page;
                return true;
            }
        return false;
    }

    /// <summary>The library this window is reading, for the self test's debug line.</summary>
    internal string ActiveLibrary => _state.ContentRoot + " (" + _state.ContentSource + ")";

    /// <summary>Lay the open row page out to its rows' height. The window does this at Load and on resize;
    /// a test has no Load, so it asks directly.</summary>
    internal void LayoutRowPages() => SizeRowPages();

    /// <summary>Scroll the page of the tab now open by a wheel notch; false when no row page is open.</summary>
    internal bool ScrollActiveRowPage(int wheelDelta)
    {
        var page = ActiveRowPage();
        if (page is null) return false;
        page.ScrollWheel(wheelDelta);
        return true;
    }

    /// <summary>Scroll the page of the tab now open by a key; false when no row page is open or the key is not a scroll key.</summary>
    internal bool ScrollActiveRowPageKey(Keys key)
    {
        var page = ActiveRowPage();
        return page is not null && page.ScrollKey(key);
    }

    /// <summary>The header's GlideLine demo button caption, for the self test to read.</summary>
    internal string GlideLineDemoButtonText() => _glideLineDemo.Text;

    /// <summary>The bold name line of one row of the tab now open, for the self test to read.</summary>
    internal string RowNameLabel(int index)
    {
        var rows = SelectedRows();
        if (index < 0 || index >= rows.Count) return "";
        foreach (var child in rows[index].Controls)
            if (child is Label label && label.Font.Bold) return label.Text;
        return "";
    }

    /// <summary>
    /// Arrow, Page and Home/End keys scroll the row page of the tab now open. The page does not have to
    /// hold focus for this: a person clicking a row's button leaves focus elsewhere, and the keys should
    /// still reach the rows below the fold.
    /// </summary>
    protected override bool ProcessKeyEventArgs(ref Message m)
    {
        var key = (Keys)m.WParam.ToInt32();
        var page = ActiveRowPage();
        if (page is not null && page.ScrollKey(key))
            return true;
        return base.ProcessKeyEventArgs(ref m);
    }


    Panel BuildHeader()
    {
        // Docked rows and a fixed-width button column, so nothing in the header depends on the window's
        // width and the folder lines never sit on top of the tool line.
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(12, 8, 12, 8) };
        // The button column must hold every tool in one row: Refresh, Play via Steam,
        // Open Course Studio, GlideLine demo, Folders and the units picker, each with its
        // 2px side margins. At 500px the last two ran past the window's right edge.
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 770f));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));

        var title = new Label { Text = "Course Studio Manager", AutoSize = true, Font = new Font(Font.FontFamily, 12, FontStyle.Bold), Dock = DockStyle.Left };
        panel.Controls.Add(title, 0, 0);

        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        _refresh = new Button { Text = "Refresh", Size = new Size(80, 26), Margin = new Padding(2, 4, 2, 4) };
        _refresh.Click += (_, _) => RefreshState();
        tools.Controls.Add(_refresh);
        _playSteam = new Button { Text = "Play via Steam", Size = new Size(130, 26), Margin = new Padding(2, 4, 2, 4) };
        _playSteam.Click += (_, _) => _runner.Scripts.OpenUrl(SteamRunUrl);
        tools.Controls.Add(_playSteam);
        _openEditor = new Button { Text = "Open Course Studio (web)", Size = new Size(170, 26), Margin = new Padding(2, 4, 2, 4) };
        _openEditor.Click += (_, _) => _runner.OpenWebEditor();
        tools.Controls.Add(_openEditor);
        _glideLineDemo = new Button { Text = "GlideLine Studio demo", Size = new Size(165, 26), Margin = new Padding(2, 4, 2, 4) };
        _glideLineDemo.Click += (_, _) => OpenLink(GlideLineDemoUrl, "the GlideLine Studio demo");
        tools.Controls.Add(_glideLineDemo);
        _folders = new Button { Text = "Folders\u2026", Size = new Size(88, 26), Margin = new Padding(2, 4, 2, 4) };
        _folders.Click += (_, _) => ChooseFolders();
        tools.Controls.Add(_folders);
        _units = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 82, Margin = new Padding(2, 4, 2, 4) };
        _units.Items.AddRange(new object[] { "feet", "meters" });
        _units.SelectedItem = _state.Settings.Units;
        _units.SelectedIndexChanged += (_, _) =>
        {
            _state.Settings.Units = _units.SelectedItem?.ToString() ?? "feet";
            _state.Settings.Save(_appDirectory);
            RefreshCourses();
            RefreshMaps();
            // The Layouts table is redrawn in the new unit; the edits in it are kept, not read back from the file.
            ShowLayoutVariant();
        };
        tools.Controls.Add(_units);
        panel.Controls.Add(tools, 1, 0);

        var lines = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, AutoSize = true };
        lines.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90f));
        lines.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        lines.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lines.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lines.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _coursesLine = new Label { AutoSize = true };
        _pluginLine = new Label { AutoSize = true };
        _gameLine = new Label { AutoSize = true };
        _unityLine = new Label { AutoSize = true, Margin = new Padding(0, 0, 12, 0) };
        _nodeLine = new Label { AutoSize = true, Margin = new Padding(0, 0, 12, 0) };
        _studioLine = new Label { AutoSize = true, Margin = new Padding(0, 0, 12, 0) };
        _catalogLine = new Label { AutoSize = true, Margin = new Padding(0, 0, 12, 0) };
        lines.Controls.Add(new Label { Text = "Courses:", AutoSize = true }, 0, 0);
        lines.Controls.Add(_coursesLine, 1, 0);
        lines.Controls.Add(new Label { Text = "Plugin:", AutoSize = true }, 0, 1);
        lines.Controls.Add(_pluginLine, 1, 1);
        lines.Controls.Add(new Label { Text = "Game:", AutoSize = true }, 0, 2);
        lines.Controls.Add(_gameLine, 1, 2);
        panel.Controls.Add(lines, 0, 1);
        panel.SetColumnSpan(lines, 2);

        var extras = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoSize = true };
        extras.Controls.Add(_unityLine);
        extras.Controls.Add(_nodeLine);
        extras.Controls.Add(_studioLine);
        extras.Controls.Add(_catalogLine);
        panel.Controls.Add(extras, 0, 2);
        panel.SetColumnSpan(extras, 2);
        return panel;
    }

    TabControl BuildTabs()
    {
        _tabs = new TabControl { Dock = DockStyle.Fill };
        var courses = new TabPage("Installed courses");
        var maps = new TabPage("Maps installed in the library");
        var layouts = new TabPage("Course layouts");
        var import = new TabPage("Import new content");
        _coursesPage = courses;
        _mapsPage = maps;
        _layoutsPage = layouts;
        _tabs.TabPages.Add(courses);
        _tabs.TabPages.Add(maps);
        _tabs.TabPages.Add(layouts);
        _tabs.TabPages.Add(import);

        var coursesPanel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        // The first row holds the buttons, the search box and the filter, and the sentence under them. It is
        // tall enough that nothing sits on top of the controls: a label placed inside the button row was
        // painted over the Install button and read as overlap.
        coursesPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
        coursesPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var coursesTop = new Panel { Dock = DockStyle.Fill };
        _coursesSummary = new Label { AutoSize = true, Location = new Point(8, 6) };
        Wrap(_coursesSummary, 16);
        coursesTop.Controls.Add(_coursesSummary);
        var coursesSentence = new Label
        {
            Text = "A course is the file the game plays: its holes, its tees and pins, and the map bundle it names.",
            AutoSize = true,
            Location = new Point(8, 66),
            ForeColor = Color.DarkGreen,
        };
        Wrap(coursesSentence, 16);
        coursesTop.Controls.Add(coursesSentence);
        var install = new Button { Text = "Install map file…", Size = new Size(150, 26), Location = new Point(8, 32) };
        install.Click += (_, _) => InstallMapFile();
        coursesTop.Controls.Add(install);
        _findCourse = new TextBox { Location = new Point(166, 33), Width = 200 };
        _findCourse.TextChanged += (_, _) => { RefreshCourses(); RefreshMaps(); };
        coursesTop.Controls.Add(_findCourse);
        _showCourses = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, Location = new Point(374, 33) };
        _showCourses.Items.AddRange(new object[] { "All courses", "Needs setup", "Missing data" });
        _showCourses.SelectedIndexChanged += (_, _) => RefreshCourses();
        coursesTop.Controls.Add(_showCourses);
        coursesPanel.Controls.Add(coursesTop, 0, 0);

        _courseScroll = new RowScrollPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8) };
        _courseRows = new FlowLayoutPanel
        {
            Location = new Point(0, 0),
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            AutoSize = false,
            WrapContents = true,
            Padding = new Padding(2),
        };
        _courseScroll.Controls.Add(_courseRows);
        coursesPanel.Controls.Add(_courseScroll, 0, 1);
        courses.Controls.Add(coursesPanel);

        // The map bundles the web editor's Map Explorer shows: what a course plays, and what is installed
        // but not playable yet. They are not courses, so they are not listed among them.
        var mapsPanel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        mapsPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        mapsPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var mapsTop = new Panel { Dock = DockStyle.Fill };
        _mapsSummary = new Label { AutoSize = true, Location = new Point(8, 6) };
        Wrap(_mapsSummary, 16);
        mapsTop.Controls.Add(_mapsSummary);
        var mapsSentence = new Label
        {
            Text = "A map bundle is the 3D scene a course plays on - not a course. One with no course yet is installed content: the Import page turns a GlideLine document or a pallet into a course that names it.",
            AutoSize = true,
            Location = new Point(8, 34),
            ForeColor = Color.DarkGreen,
        };
        Wrap(mapsSentence, 16);
        mapsTop.Controls.Add(mapsSentence);
        mapsPanel.Controls.Add(mapsTop, 0, 0);
        _mapScroll = new RowScrollPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8) };
        _mapRows = new FlowLayoutPanel
        {
            Location = new Point(0, 0),
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            AutoSize = false,
            WrapContents = true,
            Padding = new Padding(2),
        };
        _mapScroll.Controls.Add(_mapRows);
        mapsPanel.Controls.Add(_mapScroll, 0, 1);
        maps.Controls.Add(mapsPanel);

        layouts.Controls.Add(BuildLayoutsPage());

        var importPanel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        importPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        importPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var radios = new Panel { Dock = DockStyle.Fill };
        _radioStudio = new RadioButton { Text = "GlideLine course file (JSON)", AutoSize = true, Location = new Point(8, 8), Checked = true };
        _radioStudio.CheckedChanged += (_, _) => ShowImportPage();
        _radioPallet = new RadioButton { Text = "BONELAB pallet", AutoSize = true, Location = new Point(280, 8) };
        _radioPallet.CheckedChanged += (_, _) => ShowImportPage();
        radios.Controls.Add(_radioStudio);
        radios.Controls.Add(_radioPallet);
        importPanel.Controls.Add(radios, 0, 0);
        _studioPanel = BuildStudioPage();
        _palletPanel = BuildPalletPage();
        _palletPanel.Visible = false;
        importPanel.Controls.Add(_studioPanel, 0, 1);
        importPanel.Controls.Add(_palletPanel, 0, 1);
        import.Controls.Add(importPanel);
        return _tabs;
    }

    Panel BuildStudioPage()
    {
        var panel = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8) };

        // One column, in reading order, nothing pinned to a right edge: a control placed against an edge
        // computed before the window had its width is what cut a line in half. The table is as wide as the
        // page and as tall as its steps, so a sentence that wraps pushes the steps below it down instead of
        // running under them.
        var steps = new TableLayoutPanel
        {
            Location = new Point(0, 0),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(0),
        };
        FlowWidth(steps, 26);
        panel.Controls.Add(steps);

        void AddCaption(string text)
        {
            steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            steps.Controls.Add(new Label
            {
                Text = text,
                AutoSize = true,
                Margin = new Padding(4, 14, 0, 2),
                Font = new Font(Font.FontFamily, 9.5f, FontStyle.Bold),
            });
        }

        void AddLabel(Label label)
        {
            label.Margin = new Padding(16, 2, 12, 2);
            Wrap(label, 32);
            steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            steps.Controls.Add(label);
        }

        /// <summary>Controls side by side in a row as wide as the page. The stretching cell takes Percent.</summary>
        TableLayoutPanel AddCells(params (Control Control, ColumnStyle Style)[] cells)
        {
            var row = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = cells.Length,
                Margin = new Padding(16, 2, 12, 2),
                Padding = new Padding(0),
            };
            FlowWidth(row, 26);
            foreach (var (control, style) in cells)
            {
                row.ColumnStyles.Add(style);
                control.Dock = DockStyle.Fill;
                control.Margin = new Padding(0, 0, 6, 0);
                row.Controls.Add(control, row.Controls.Count, 0);
            }
            steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            steps.Controls.Add(row);
            return row;
        }

        // 1 · The document, with its buttons in the same row so they cannot land on top of the box.
        AddCaption("1 · File");
        var choose = new Button { Text = "Choose…", Size = new Size(96, 26) };
        choose.Click += (_, _) => ChooseDocument();
        var clear = new Button { Text = "Clear", Size = new Size(76, 26) };
        clear.Click += (_, _) =>
        {
            _document = null;
            _documentPath.Text = "";
            _probeLine.Text = "Nothing chosen yet.";
            _preview.Image = null;
            _cardImage = "";
            _baseCourse.Tag = null;
            _draft = new ConversionDraft();
            RefreshImportControls();
        };
        _documentPath = new TextBox { Width = 520 };
        AddCells((_documentPath, new ColumnStyle(SizeType.Percent, 100)),
            (choose, new ColumnStyle(SizeType.Absolute, 102)),
            (clear, new ColumnStyle(SizeType.Absolute, 82)));

        // 2 · What the file holds, read back from the file itself.
        AddCaption("2 · What it is");
        _probeLine = new Label { AutoSize = true, Text = "Nothing chosen yet." };
        AddLabel(_probeLine);

        // 3 · The course. Every label sits above its own box: on one line the labels and the boxes overlapped,
        // and the base-course box sat where nothing said what it was.
        AddCaption("3 · Course");
        var fields = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            Margin = new Padding(16, 2, 12, 2),
        };
        FlowWidth(fields, 26);
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 270));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _courseName = new TextBox { Width = 260, AccessibleName = "Course name" };
        _courseId = new TextBox { Width = 220, AccessibleName = "Course id" };
        _baseCourse = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, AccessibleName = "Base course" };
        _baseCourse.SelectedIndexChanged += (_, _) => _baseCourse.Tag = "chosen";
        _waterDrop = new TextBox { Width = 160, Text = "5", AccessibleName = "Water drop (feet)" };
        void AddField(string caption, Control box, int column)
        {
            fields.Controls.Add(new Label
            {
                Text = caption,
                AutoSize = true,
                Dock = DockStyle.Bottom,
                Margin = new Padding(0, 0, 6, 0),
            }, column, 0);
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(0, 2, 6, 0);
            fields.Controls.Add(box, column, 1);
        }
        AddField("Course name", _courseName, 0);
        AddField("Course id", _courseId, 1);
        AddField("Base course", _baseCourse, 2);
        AddField("Water drop (ft)", _waterDrop, 3);
        steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        steps.Controls.Add(fields);
        _baseHint = new Label { AutoSize = true };
        AddLabel(_baseHint);
        _baseRecommend = new Label { AutoSize = true, ForeColor = Color.DarkGreen };
        AddLabel(_baseRecommend);

        // 4 · How it plays, one choice per row. The choice the page opens on is the one this machine can
        // actually carry out: a machine with the editor, a project, node and a checkout starts on the built
        // map, because that is the map the library's courses are. Without them only the port can run.
        AddCaption("4 · How it plays");
        _playBuild = new RadioButton { Text = "Build the GlideLine map - a real scene built in Unity", AutoSize = true, Margin = new Padding(16, 2, 12, 2) };
        _playOnBase = new RadioButton { Text = "Play on a game course - the document's holes on a shipped course, no scene built", AutoSize = true, Margin = new Padding(16, 2, 12, 2) };
        _playBuild.CheckedChanged += (_, _) => { if (_playBuild.Checked) _playOnBase.Checked = false; RefreshImportControls(); };
        _playOnBase.CheckedChanged += (_, _) => { if (_playOnBase.Checked) _playBuild.Checked = false; RefreshImportControls(); };
        steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        steps.Controls.Add(_playBuild);
        steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        steps.Controls.Add(_playOnBase);
        _includeDocumentLayouts = new CheckBox
        {
            Text = "Include every layout in the document",
            AutoSize = true,
            Checked = true,
            Margin = new Padding(16, 2, 12, 2),
        };
        steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        steps.Controls.Add(_includeDocumentLayouts);
        AddLabel(new Label
        {
            Text = "Checked installs every document layout into one course. Uncheck to install only the active layout; "
                + "the Course layouts tab can then edit the installed variants.",
            AutoSize = true,
            ForeColor = Color.DarkGreen,
        });
        // The opening choice is set after the whole page exists: RefreshImportControls, which a radio's
        // change runs, walks the prereq blocks and the hint labels, and they are built below this.
        _playBuild.Tag = MapBuildReady();

        // 5 · What the map build needs. Each thing is its own block, unbordered: whether this machine has it,
        // what it is for, where to get it, and where it was found. A block says "missing" with the reason
        // instead of the build failing quietly later.
        AddCaption("5 · What the map build needs");
        _needIntro = new Label
        {
            Text = "Each block says whether this machine has the thing and where it found it. Nothing else has "
                + "to be started: the GlideLine dev server (port 5199) and the document server (port 8791) are "
                + "started by the build and stopped when it finishes.",
            AutoSize = true,
        };
        AddLabel(_needIntro);
        _needPanel = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Margin = new Padding(0),
        };
        FlowWidth(_needPanel, 26);
        steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        steps.Controls.Add(_needPanel);

        void AddPrereq(string key, string title, string purpose, string? url, string urlText, string? pickTip, string? guide = null)
        {
            var block = new TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Margin = new Padding(16, 6, 12, 0),
            };
            FlowWidth(block, 26);
            var head = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Margin = new Padding(0),
            };
            head.Controls.Add(new Label
            {
                Text = title,
                AutoSize = true,
                Font = new Font(Font.FontFamily, 9, FontStyle.Bold),
                Margin = new Padding(0, 4, 10, 0),
            });
            var state = new Label { AutoSize = true, Margin = new Padding(0, 4, 10, 0) };
            head.Controls.Add(state);
            Control link;
            if (string.IsNullOrEmpty(url))
            {
                // A repo-specific answer belongs in this window, not at a generic Unity help page.
                // A button also gives UIA an InvokePattern, so the guide can be driven without a mouse.
                link = SmallButton(urlText, (_, _) =>
                {
                    foreach (var line in (guide ?? string.Empty).Split('\n')) WriteLine(line.Trim());
                }, "Shows what the scene-build project is and how to name it.");
            }
            else
            {
                var linkLabel = new LinkLabel { Text = urlText, AutoSize = true, Margin = new Padding(0, 4, 10, 0) };
                linkLabel.Links.Add(0, linkLabel.Text.Length);
                linkLabel.Click += (_, _) => OpenLink(url, title);
                link = linkLabel;
            }
            head.Controls.Add(link);
            if (pickTip != null) head.Controls.Add(SmallButton("Point to it…", (_, _) => PickPrereq(key), pickTip));
            var why = new Label { Text = purpose, AutoSize = true, Margin = new Padding(0, 2, 12, 0), ForeColor = Color.DarkGray };
            Wrap(why, 40);
            var path = new Label { AutoSize = true, Margin = new Padding(0, 2, 12, 0), ForeColor = Color.DimGray };
            Wrap(path, 40);
            block.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            block.Controls.Add(head);
            block.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            block.Controls.Add(why);
            block.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            block.Controls.Add(path);
            _needPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _needPanel.Controls.Add(block);
            _prereqs.Add(new PrereqRow { Key = key, State = state, Path = path });
        }

        AddPrereq("unity", "Unity editor",
            "Builds the map scene with -batchmode. Unity is not redistributable, so nothing here installs it for you.",
            "https://unity.com/download", "Get Unity with Unity Hub", "Choose the Editor folder that holds Unity.exe.");
        AddPrereq("unityProject", "Unity project",
            "The project the scene is built in. It names the Unity version the build asks for.",
            null, "What the build project is",
            "Choose the project folder that holds Assets and ProjectSettings.", UnityProjectGuide);
        AddPrereq("node", "Node.js",
            "Runs the tree export that turns the document into the Unity data files.",
            "https://nodejs.org/en/download", "Get Node.js", null);
        AddPrereq("studio", "GlideLine checkout",
            "The Studio source the map's assets and the export script come from.",
            "https://github.com/Sulphuric6297/GlideLine", "Get GlideLine on GitHub",
            "Choose the GlideLine folder that holds package.json.");
        AddPrereq("studioModules", "npm install run in that checkout",
            "The checkout's own node_modules, which the tree export needs to run.",
            "https://docs.npmjs.com/cli/v10/commands/npm-install", "About npm install", null);

        // 6 · Card, at the left under the steps: this used to be a column pinned to the page's right edge,
        // which the page's own scrolling moved about and cut.
        AddCaption("6 · Card");
        _preview = new PictureBox { Size = new Size(244, 220), SizeMode = PictureBoxSizeMode.Zoom };
        var cardButtons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        cardButtons.Controls.Add(SmallButton("Draw preview", (_, _) => DrawPreview(), "Draw the document top-down and show it here; it also becomes the selector card."));
        cardButtons.Controls.Add(SmallButton("Import card PNG", (_, _) => ImportCardImage(), "Choose a PNG picture to use as this course's selector card. It is copied into the course library and named in the course JSON; the card it replaces is backed up."));
        var cardRow = AddCells((_preview, new ColumnStyle(SizeType.Absolute, 250)),
            (cardButtons, new ColumnStyle(SizeType.Percent, 100)));
        cardRow.MinimumSize = new Size(0, 224);

        // 7 · Install. The credit box has its own label above it and the explanation is a wrapped line under
        // it, where the text that used to run off the window's edge can be read.
        AddCaption("7 · Install");
        _installButton = new Button { Text = "Install", Size = new Size(190, 30), Margin = new Padding(16, 2, 12, 4) };
        _installButton.Click += (_, _) => InstallChosen();
        steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        steps.Controls.Add(_installButton);
        var creditLabel = new Label
        {
            Text = "Credit note - where this course's art came from:",
            AutoSize = true,
            Margin = new Padding(16, 2, 12, 0),
        };
        Wrap(creditLabel, 32);
        steps.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        steps.Controls.Add(creditLabel);
        _permission = new TextBox { Width = 460, AccessibleName = "Credit note" };
        AddCells((_permission, new ColumnStyle(SizeType.Percent, 100)));
        AddLabel(new Label
        {
            Text = "Hole lengths, pars, tee pads and pins are installed from the document as they are - edit "
                + "them on the Course layouts tab. Install names any missing build need before it writes anything.",
            AutoSize = true,
            ForeColor = Color.DarkGreen,
        });
        ApplyOpeningPlayChoice();
        return panel;
    }
    Panel BuildPalletPage()
    {
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };

        var step1 = new Label { Text = "1 · Pallet", AutoSize = true, Location = new Point(4, 6) };
        panel.Controls.Add(step1);
        _palletPath = new TextBox { Location = new Point(120, 5), Width = 520, Anchor = AnchorStyles.Top | AnchorStyles.Left };
        Stretch(_palletPath, 330);
        panel.Controls.Add(_palletPath);
        var choose = new Button { Text = "Choose…", Size = new Size(90, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left, Location = new Point(0, 4) };
        RightEdge(choose, 190);
        choose.Click += (_, _) => ChoosePallet();
        panel.Controls.Add(choose);
        var clear = new Button { Text = "Clear", Size = new Size(70, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left, Location = new Point(0, 4) };
        RightEdge(clear, 96);
        clear.Click += (_, _) => { _palletSource = null; _palletPath.Text = ""; _palletLine.Text = ""; _palletCatalog.Rows.Clear(); _scenePick.Items.Clear(); };
        panel.Controls.Add(clear);
        _palletLine = new Label { AutoSize = true, Location = new Point(4, 34), Text = "Nothing chosen yet." };
        panel.Controls.Add(_palletLine);

        var step2 = new Label { Text = "2 · What it is", AutoSize = true, Location = new Point(4, 58) };
        panel.Controls.Add(step2);
        _palletCatalog = new DataGridView
        {
            Location = new Point(4, 80),
            Size = new Size(700, 120),
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            AllowUserToAddRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        };
        Stretch(_palletCatalog, 30);
        _palletCatalog.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Pallet", FillWeight = 60, Name = "pallet" });
        _palletCatalog.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Version", FillWeight = 30, Name = "version" });
        _palletCatalog.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "File", FillWeight = 60, Name = "file" });
        panel.Controls.Add(_palletCatalog);

        var step3 = new Label { Text = "Scene (only scenes with Unity content are offered)", AutoSize = true, Location = new Point(4, 212) };
        panel.Controls.Add(step3);
        _palletPage = new TextBox
        {
            Location = new Point(0, 206),
            Width = 300,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            PlaceholderText = "mod page URL (recorded with the course)",
        };
        RightEdge(_palletPage, 326);
        panel.Controls.Add(_palletPage);
        _scenePick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Location = new Point(120, 206) };
        _scenePick.SelectedIndexChanged += (_, _) =>
        {
            var scene = _scenePick.SelectedItem as PalletSource.SceneRow;
            if (scene == null) return;
            if (_palletId.Text.Length == 0 || _palletId.Tag == scene) _palletId.Text = scene.Slug;
            if (_palletName.Text.Length == 0 || _palletName.Tag == scene) _palletName.Text = scene.Name;
            _palletId.Tag = scene;
            _palletName.Tag = scene;
            var missing = scene.Missing.Count > 0 ? $"Missing from this pallet: {string.Join(", ", scene.Missing)}" : "Nothing missing.";
            _palletLine.Text = $"{_palletSource?.SummaryLine ?? ""} · {scene.Summary} · {missing}";
        };
        panel.Controls.Add(_scenePick);

        var step4 = new Label { Text = "3 · Course", AutoSize = true, Location = new Point(4, 244) };
        panel.Controls.Add(step4);
        _palletId = new TextBox { Location = new Point(120, 242), Width = 180 };
        _palletName = new TextBox { Location = new Point(312, 242), Width = 240 };
        _palletBase = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Anchor = AnchorStyles.Top | AnchorStyles.Left, Location = new Point(0, 242) };
        RightEdge(_palletBase, 186);
        _palletHoles = new NumericUpDown { Minimum = 1, Maximum = 18, Value = 9, Width = 60, Location = new Point(560, 242) };
        panel.Controls.Add(_palletId);
        panel.Controls.Add(_palletName);
        panel.Controls.Add(_palletBase);
        panel.Controls.Add(_palletHoles);

        var step5 = new Label { Text = "4 · Install", AutoSize = true, Location = new Point(4, 278) };
        panel.Controls.Add(step5);
        var import = new Button { Text = "Add the scene with a basket at each hole", Size = new Size(260, 30), Location = new Point(4, 296) };
        import.Click += (_, _) => ImportPallet();
        panel.Controls.Add(import);
        var openStudio = new Button { Text = "Open Course Studio (web)", Size = new Size(180, 30), Location = new Point(274, 296) };
        openStudio.Click += (_, _) => _runner.OpenWebEditor();
        panel.Controls.Add(openStudio);
        var note = new Label
        {
            Text = "A pallet scene has no holes, tees, pins, OB or mandos - those live in the pallet's Unity scene, "
                + "not in its data. The scene gets baskets at its own pin spots, and holes, tee pads, pins and OB "
                + "are set afterwards in the Course Studio editor. If you want a map that plays as the pallet looks, "
                + "take the holes from the pallet's scene and fill the hole & tee table by hand, then Build the "
                + "GlideLine map. Marrow's own packing rules for a PC pallet: "
                + "https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/BuildPallet.md; its level docs: "
                + "https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/Levels.md",
            AutoSize = true,
            Location = new Point(4, 334),
            MaximumSize = new Size(660, 0),
        };
        Wrap(note, 30);
        panel.Controls.Add(note);
        return panel;
    }

    Panel BuildLog()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 2 };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        var label = new Label { Text = "Log", AutoSize = true, Location = new Point(4, 6) };
        panel.Controls.Add(label, 0, 0);
        _cancel = new Button { Text = "Cancel", Size = new Size(100, 24), Enabled = false };
        _cancel.Click += (_, _) =>
        {
            _runner.Scripts.Cancel();
            WriteLine("cancelled the running script; anything it had already written stays.");
        };
        panel.Controls.Add(_cancel, 1, 0);
        _log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = false };
        panel.Controls.Add(_log, 0, 1);
        return panel;
    }

    /// <summary>A button as wide as its own text, so a long caption is never cut off.</summary>
    Button SmallButton(string text, EventHandler handler, string? tip = null)
    {
        var button = new Button { Text = text, MinimumSize = new Size(140, 26) };
        button.Size = new Size(Math.Max(140, TextRenderer.MeasureText(text, button.Font, new Size(0, 26), TextFormatFlags.NoPrefix).Width + 22), 26);
        button.Click += handler;
        if (!string.IsNullOrEmpty(tip)) _tips.SetToolTip(button, tip!);
        return button;
    }

    /// <summary>The one-line explanation of a choice, held by the tooltip.</summary>
    void Tip(Control control, string text) => _tips.SetToolTip(control, text);

    /// <summary>Every dropdown and button carries one line saying what the choice does.</summary>
    void ApplyTooltips()
    {
        Tip(_units, "Units this window shows. The course files always hold metres.");
        Tip(_refresh, "Re-read the game, the plugin folder, the library and the catalog.");
        Tip(_playSteam, "Launch Disc Golf Masters through Steam (steam://run/2819400). Steam starts the game, or focuses it if it is already running.");
        Tip(_openEditor, "Open the offline Course Studio editor for this plugin folder.");
        Tip(_glideLineDemo, "Open the public GlideLine Studio demo in the browser, where a course document is made before it is imported here.");
        Tip(_documentPath, "A GlideLine course file: JSON, whatever the extension Studio gave it. Drop it anywhere in this window instead.");
        Tip(_courseName, "The name the game shows. Blank keeps the document's own name.");
        Tip(_courseId, "The course id: the file in Courses, the map folder and the scene name.");
        Tip(_baseCourse, "The game course whose runtime layout these holes are placed over. Its hole lengths come from the catalog the game wrote.");
        Tip(_waterDrop, "Retired: water tiles now sit at their own banks' level at any elevation, so this value is ignored by the build. Kept so older import scripts still run.");
        Tip(_playBuild, "Build the scene: Studio assets, tree export, Unity build, then the bundle in the library. Minutes.");
        Tip(_playOnBase, "No Unity build: holes, tee pads, pins, card and par from the document over a game course.");
        Tip(_installButton, "Do whatever the How it plays choice above says. Enter also runs it.");
        Tip(_preview, "The document drawn top-down; it becomes the course card.");
        Tip(_permission, "Credit for this course's art: the mod page URL, or a line saying you may use it. Recorded with the course so the credit travels with it; needed to export a course with an imported map.");
        Tip(_palletPath, "A BONELAB pallet ZIP, or the folder you extracted it into.");
        Tip(_palletPage, "The mod page this pallet came from. Recorded in the ledger as attribution; it is not a legal determination.");
        Tip(_scenePick, "A scene the pallet's catalog carries a Unity bundle for. Scenes with no bundle are not offered.");
        Tip(_palletId, "The course id this scene is installed under.");
        Tip(_palletName, "The name the game shows.");
        Tip(_palletBase, "The game course the scene's runtime layout is built over.");
        Tip(_palletHoles, "How many baskets to place at the scene's own pin spots.");
        Tip(_cancel, "Kill the script this window started. Anything it already wrote stays.");
        Tip(_findCourse, "Filter the course list by name or id.");
        Tip(_showCourses, "Show every course, only the ones needing setup, or only the ones missing data.");
    }

    void WriteLine(string line)
    {
        if (_log.InvokeRequired)
        {
            // BeginInvoke with no argument array hands DynamicInvoke zero arguments for a one-parameter
            // method, which throws TargetParameterCountException on the window's thread - the crash a
            // Validate run showed. The line travels with the delegate.
            _log.BeginInvoke(new Action<string>(WriteLine), new object[] { line });
            return;
        }
        _log.AppendText(line + "\n");
        if (_log.Text.Length > 200_000) _log.Text = _log.Text[^80_000..];
        // The on-screen log is cut when the window closes, so every line is also kept in a plain file;
        // it is what a person pastes when something went wrong, and what the UI checks read.
        try
        {
            File.AppendAllText(SessionLogPath, line + "\n");
        }
        catch
        {
            // A log file that cannot be written is not a reason to fail an import.
        }
    }

    /// <summary>The window's log, kept beside the other temporary files so a run can be read after it closes.</summary>
    static string SessionLogPath => Path.Combine(Path.GetTempPath(), "dgm-course-studio-manager.log");

    void RefreshState()
    {
        _state = LibraryState.Detect(_appDirectory);
        _runner.State = _state;
        _units.SelectedItem = _state.Settings.Units;

        _courses = _state.ListCourses();
        _maps = _state.ListMaps();
        _coursesLine.Text = $"{_state.ContentRoot} ({_state.ContentSource}); {_courses.Count} course(s), {_maps.Count} map bundle(s)";
        _pluginLine.Text = string.IsNullOrEmpty(_state.PluginFolder) ? "no plugin folder found" : $"{_state.PluginFolder} ({_state.PluginSource})";
        _gameLine.Text = _state.GameRunning
            ? $"RUNNING ({_state.GameRoot}) - close it before installing"
            : $"{_state.GameRoot} ({_state.GameSource})";
        _gameLine.ForeColor = _state.GameRunning ? Color.Firebrick : SystemColors.ControlText;
        _unityLine.Text = $"Unity: {(string.IsNullOrEmpty(_state.UnityExe) ? "not found" : Path.GetFileNameWithoutExtension(_state.UnityExe))}"
            + (string.IsNullOrEmpty(_state.UnityVersion) ? "" : $" (project names {_state.UnityVersion})");
        _nodeLine.Text = $"node: {(string.IsNullOrEmpty(_state.NodeExe) ? "not found" : Path.GetFileNameWithoutExtension(_state.NodeExe))}";
        _studioLine.Text = $"Studio: {(string.IsNullOrEmpty(_state.StudioRoot) ? "not found" : _state.StudioRoot)}"
            + (string.IsNullOrEmpty(_state.StudioVersion) ? "" : $" v{_state.StudioVersion}");
        _catalogLine.Text = File.Exists(_state.CatalogPath)
            ? $"catalog: written by the game \u2014 {_state.CatalogCourseCount} course(s)" : "catalog: not written yet";
        FillBaseCourses();
        RefreshCourses();
        RefreshMaps();
        RefreshLayouts();
        RefreshImportControls();
    }

    /// <summary>
    /// Re-read the library after an install or removal changed it on disk. <c>RefreshCourses</c> and
    /// <c>RefreshMaps</c> only re-render the last read, so a course that was just installed or removed
    /// would stay on screen until the Refresh button was pressed. This re-lists courses and maps from
    /// the current files, then re-renders every page from the fresh read; it does not re-detect the
    /// game, plugin folder or settings, which an install does not change.
    /// </summary>
    internal void ReloadLibrary()
    {
        _courses = _state.ListCourses();
        _maps = _state.ListMaps();
        OnUi(() => { RefreshCourses(); RefreshMaps(); RefreshLayouts(); });
    }

    /// <summary>
    /// The base-course dropdown, from the catalog the game wrote. A course the catalog does not name
    /// cannot be chosen, because the port takes the base hole lengths from that file.
    /// </summary>
    void FillBaseCourses()
    {
        _catalogCourses = _state.ReadBaseCatalog();
        _baseCourse.Items.Clear();
        _palletBase.Items.Clear();
        foreach (var course in _catalogCourses)
        {
            _baseCourse.Items.Add(course);
            _palletBase.Items.Add(course);
        }
        var preferred = _catalogCourses.FirstOrDefault(course => course.Id == "MinokaSprings") ?? _catalogCourses.FirstOrDefault();
        _baseCourse.SelectedItem = preferred;
        _palletBase.SelectedItem = _catalogCourses.FirstOrDefault(course => course.Id == "CanonPark") ?? preferred;
    }

    void RefreshCourses()
    {
        if (_courseRows.InvokeRequired)
        {
            BeginInvoke(new Action(RefreshCourses));
            return;
        }
        _courseRows.Controls.Clear();
        _courseRowPanels.Clear();
        _listRows.Clear();
        var find = _findCourse.Text.Trim();
        var show = _showCourses.SelectedIndex;
        var shown = _courses.Where(entry =>
            (find.Length == 0 || entry.Name.Contains(find, StringComparison.OrdinalIgnoreCase) || entry.Id.Contains(find, StringComparison.OrdinalIgnoreCase))
            && show switch
            {
                1 => entry.Problem.Length > 0,
                2 => entry.HasImportedMap && !entry.HasBundle,
                _ => true,
            }).ToList();
        _coursesSummary.Text = $"Installed in {_state.ContentRoot} - {shown.Count} course(s) shown of {_courses.Count}";
        foreach (var entry in shown)
        {
            var row = BuildCourseRow(entry);
            _courseRowPanels.Add(row);
            _courseRows.Controls.Add(row);
        }
        SizeRowPages();
    }

    /// <summary>
    /// The map bundles, filtered by the same box as the courses: what a course plays and what is installed
    /// with no course yet. A bundle a course names is not repeated as its own row.
    /// </summary>
    void RefreshMaps()
    {
        if (_mapRows.InvokeRequired)
        {
            BeginInvoke(new Action(RefreshMaps));
            return;
        }
        _mapRows.Controls.Clear();
        _mapRowPanels.Clear();
        _listRows.Clear();
        var find = _findCourse.Text.Trim();
        var shown = _maps.Where(map =>
            find.Length == 0 || map.Name.Contains(find, StringComparison.OrdinalIgnoreCase) || map.Id.Contains(find, StringComparison.OrdinalIgnoreCase)).ToList();
        _mapsSummary.Text = $"Installed in {_state.MapsFolder} - {shown.Count} map bundle(s) shown of {_maps.Count}";
        foreach (var map in shown)
        {
            var row = BuildMapRow(map);
            _mapRowPanels.Add(row);
            _mapRows.Controls.Add(row);
        }
        SizeRowPages();
    }

    Panel BuildMapRow(MapEntry map)
    {
        // One line each, wrapped to the row's width, buttons under the last line: the scene path and the
        // overview path are long enough to run past the window at a normal size, which is what read as a
        // cut-off line above a cut-off Open folder button.
        var layout = NewListRow();
        var row = layout.Panel;
        AddRowLine(layout, new Label
        {
            Text = $"{map.Name} ({map.Id})",
            AutoSize = true,
            Font = new Font(Font.FontFamily, 10, FontStyle.Bold),
        });
        var badge = new Label { Text = map.MapBadge, AutoSize = true };
        badge.BackColor = map.Exists ? Color.FromArgb(220, 236, 220) : Color.FromArgb(240, 220, 220);
        AddRowLine(layout, badge);
        AddRowLine(layout, new Label
        {
            Text = map.Problem,
            AutoSize = true,
            ForeColor = map.Problem.StartsWith("plays fine") ? Color.DarkGreen : Color.Firebrick,
        });
        AddRowLine(layout, new Label { Text = map.SummaryLine(_state.Settings.Units == "feet"), AutoSize = true });
        if (map.HasCourse)
        {
            AddRowLine(layout, new Label { Text = $"played by {map.CourseName} ({map.CourseId})", AutoSize = true });
        }
        if (File.Exists(map.PreviewFile))
        {
            AddRowLine(layout, new Label
            {
                Text = "overview: " + LibraryState.RelativeTo(_state.PluginFolder, map.PreviewFile),
                AutoSize = true,
            });
        }

        var open = RowButton("Open folder", (_, _) =>
            _runner.OpenFolder(map.Exists ? Path.GetDirectoryName(map.BundleFile) ?? _state.MapsFolder : _state.MapsFolder));
        layout.Buttons.Controls.Add(open);
        Tip(open, "Open the folder this bundle sits in.");
        if (map.HasCourse)
        {
            // A course whose bundle is missing shows here, and its removal starts here too - the
            // Courses page is not the only place a person looks for it.
            var courseEntry = _courses.FirstOrDefault(candidate => string.Equals(candidate.Id, map.CourseId, StringComparison.OrdinalIgnoreCase));
            if (courseEntry != null) layout.Buttons.Controls.Add(RowButton("Remove course", (_, _) => RemoveCourse(courseEntry)));
        }
        else
        {
            layout.Buttons.Controls.Add(RowButton("Remove bundle", (_, _) => RemoveMap(map)));
        }
        return row;
    }

    Panel BuildCourseRow(CourseEntry entry)
    {
        var layout = NewListRow();
        var row = layout.Panel;
        AddRowLine(layout, new Label
        {
            Text = $"{entry.Name} ({entry.Id})",
            AutoSize = true,
            Font = new Font(Font.FontFamily, 10, FontStyle.Bold),
        });
        // GLIDELINE or BONELAB only. A course this app did not install carries no badge at all.
        var badge = new Label { Text = entry.Badge, AutoSize = true, Visible = entry.Badge.Length > 0 };
        badge.BackColor = Color.FromArgb(220, 236, 220);
        AddRowLine(layout, badge);
        AddRowLine(layout, new Label
        {
            Text = entry.Problem.Length > 0
                ? entry.Problem
                : entry.Validated ? "plays fine (validated)" : "plays fine",
            AutoSize = true,
            ForeColor = entry.Problem.Length > 0 ? Color.Firebrick : Color.DarkGreen,
        });
        AddRowLine(layout, new Label { Text = entry.SummaryLine(_state.Settings.Units == "feet"), AutoSize = true });
        // Par is not shown here: which par a hole plays depends on the layout the game is on, and that is
        // the Course layouts page's table. This line says only what the course file always carries.
        if (!string.IsNullOrEmpty(entry.SourceDocument))
        {
            AddRowLine(layout, new Label { Text = "from " + Path.GetFileName(entry.SourceDocument), AutoSize = true });
        }
        // A BONELAB scene has no document to export from, so the reason is said above the buttons.
        var ledgerBadge = ImportLedger.BadgeFor(_state, entry.Id);
        if (ledgerBadge == "BONELAB")
        {
            AddRowLine(layout, new Label
            {
                Text = "no export: a BONELAB scene has no course document to rebuild a map file from",
                AutoSize = true,
                ForeColor = Color.DarkOrange,
            });
        }

        layout.Buttons.Controls.Add(RowButton("Validate", (_, _) => Run("validating", () => { _runner.ValidateCourse(entry); RefreshCourses(); })));
        layout.Buttons.Controls.Add(RowButton("Open folder", (_, _) => _runner.OpenFolder(string.IsNullOrEmpty(entry.MapFolder) ? _state.DataFolder : entry.MapFolder)));
        // Edit the GlideLine document, then rebuild from the JSON file chosen in the picker:
        // layouts are read back from the installed course, so only the map itself is re-built,
        // not re-entered. A BONELAB scene has no GlideLine document to rebuild from.
        var rebuild = RowButton("Rebuild from JSON", (_, _) => RebuildFromJson(entry));
        if (ledgerBadge == "BONELAB") rebuild.Enabled = false;
        layout.Buttons.Controls.Add(rebuild);
        var export = RowButton("Export as map file", (_, _) => ExportZip(entry));
        layout.Buttons.Controls.Add(export);
        layout.Buttons.Controls.Add(RowButton("Remove installed course", (_, _) => RemoveCourse(entry)));
        if (ledgerBadge == "BONELAB") export.Enabled = false;
        return row;
    }

    /// <summary>
    /// The Layouts page: the tee and pin variants one installed course offers. Layouts belong to a course,
    /// not to a document, so they are edited here rather than on the Import page.
    /// </summary>
    Panel BuildLayoutsPage()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        // The top row holds the sentence, then the two pickers, then the summary on its own line below them,
        // so nothing is painted over a control at any window width.
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var top = new Panel { Dock = DockStyle.Fill };
        var intro = new Label
        {
            Text = "A layout is one tee-and-pin variant of a course. The game offers them in its course selector, "
                + "and each keeps its own personal best. Only the holes you change carry an override - the rest play the course's base holes.",
            AutoSize = true,
            Location = new Point(8, 6),
        };
        Wrap(intro, 16);
        top.Controls.Add(intro);
        top.Controls.Add(new Label { Text = "Course:", AutoSize = true, Location = new Point(8, 68) });
        _layoutCoursePick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Location = new Point(64, 64) };
        _layoutCoursePick.SelectedIndexChanged += (_, _) => BuildLayoutVariants();
        top.Controls.Add(_layoutCoursePick);
        top.Controls.Add(new Label { Text = "Layout:", AutoSize = true, Location = new Point(336, 68) });
        _layoutVariantPick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, Location = new Point(392, 64) };
        _layoutVariantPick.SelectedIndexChanged += (_, _) => ShowLayoutVariant();
        top.Controls.Add(_layoutVariantPick);
        _layoutSummary = new Label { AutoSize = true, Location = new Point(8, 96) };
        Wrap(_layoutSummary, 16);
        top.Controls.Add(_layoutSummary);
        panel.Controls.Add(top, 0, 0);

        // The page is rows, not fixed coordinates: the buttons, the naming row, the hole table, Save and the
        // note each get a row of their own, so a wrapped sentence or a taller table never lands on a button.
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8) };
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        row.Controls.Add(SmallButton("Reload from the course file", (_, _) => BuildLayoutVariants(), "Throw away the edits in this page and read the layouts back from the course."));
        row.Controls.Add(SmallButton("Add layout", (_, _) => AddLayoutVariant(_layoutId.Text, _layoutName.Text), "A new variant, starting as a copy of the one shown now. It is written when you save."));
        row.Controls.Add(SmallButton("Remove this layout", (_, _) => RemoveLayoutVariant(_layoutId.Text), "Drop the variant shown now. The course changes only when you save."));
        row.Controls.Add(SmallButton("Make this the default", (_, _) => MakeDefaultVariant(_layoutId.Text), "The variant the course opens on, and the one autostart resolves to."));
        row.Controls.Add(SmallButton("Export CSV", (_, _) => SaveLayoutCsv(), "Write the hole & tee table as the CSV the Course Studio editor reads back: pad colours and basket letters, one block per layout when the course has several."));
        row.Controls.Add(SmallButton("Import CSV", (_, _) => LoadLayoutCsv(), "Read a hole & tee table CSV onto the layouts in this page; rows that cannot be used are reported, not guessed. Lengths are not in that CSV, so they stay as they are."));
        body.Controls.Add(row, 0, 0);

        var naming = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        naming.Controls.Add(new Label { Text = "Layout name:", AutoSize = true, Padding = new Padding(4, 6, 4, 4) });
        _layoutName = new TextBox { Width = 180, Margin = new Padding(2, 4, 8, 2), AccessibleName = "Layout name" };
        naming.Controls.Add(_layoutName);
        naming.Controls.Add(new Label { Text = "Layout id:", AutoSize = true, Padding = new Padding(4, 6, 4, 4) });
        _layoutId = new TextBox { Width = 140, Margin = new Padding(2, 4, 8, 2), AccessibleName = "Layout id" };
        naming.Controls.Add(_layoutId);
        _layoutDefault = new CheckBox { Text = "default", AutoSize = true, Margin = new Padding(4, 8, 8, 2) };
        _layoutDefault.CheckedChanged += (_, _) => SetDefaultFlag();
        naming.Controls.Add(_layoutDefault);
        body.Controls.Add(naming, 0, 1);

        // How many holes the course plays lives here, not on the Import page: a GlideLine document is
        // installed with every hole it holds, and trimming is a decision about the installed course.
        var holes = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        holes.Controls.Add(new Label { Text = "Holes this course plays:", AutoSize = true, Padding = new Padding(4, 6, 4, 4) });
        _layoutHoleCount = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 60, Margin = new Padding(2, 4, 8, 2) };
        for (int count = 1; count <= HolePlan.MaxHoles; count++) _layoutHoleCount.Items.Add(count);
        holes.Controls.Add(_layoutHoleCount);
        _layoutTrimButton = SmallButton("Trim to this many", (_, _) => TrimLayoutHoles(), "Drop the holes past this number from the course: its hole list, and any layout override naming a hole past it. The course JSON is backed up, and this cannot be undone except by importing the course again.");
        holes.Controls.Add(_layoutTrimButton);
        holes.Controls.Add(new Label { Text = "Pars, lengths, tee pads and pins are edited in the table below.", AutoSize = true, Padding = new Padding(10, 6, 4, 4), ForeColor = Color.DarkGreen });
        body.Controls.Add(holes, 0, 2);

        _layoutTable = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        };
        _layoutTable.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Hole", FillWeight = 25, Name = "hole", ReadOnly = true });
        _layoutTable.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Par", FillWeight = 25, Name = "par" });
        _layoutTable.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Length (m)", FillWeight = 35, Name = "length" });
        _layoutTable.Columns.Add(new DataGridViewComboBoxColumn { HeaderText = "Tee pad", FillWeight = 35, Name = "tee" });
        _layoutTable.Columns.Add(new DataGridViewComboBoxColumn { HeaderText = "Pin", FillWeight = 35, Name = "pin" });
        _layoutTable.CellEndEdit += (_, e) => CaptureLayoutCell(e.RowIndex);
        body.Controls.Add(_layoutTable, 0, 3);

        var save = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        _layoutSaveButton = SmallButton("Save layouts to the course", (_, _) => SaveLayoutVariants(), "Writes the layout list onto this course file: staged, read back through the loader's own schema, then installed. The previous course JSON is kept.");
        save.Controls.Add(_layoutSaveButton);
        body.Controls.Add(save, 0, 4);

        var note = new Label
        {
            Text = "Nothing here changes the course until Save. A course that uses autoLayout cannot carry layouts, and the "
                + "game must be closed. The tee pad column lists the pad colours the game plays - White, Blue, Red, Yellow, "
                + "Black - and the pin column the basket letters A-E; the course file keeps the variant names behind them.",
            AutoSize = true,
            ForeColor = Color.DarkGreen,
        };
        Wrap(note, 16);
        body.Controls.Add(note, 0, 5);
        panel.Controls.Add(body, 0, 1);
        return panel;
    }

    /// <summary>One layout variant of an installed course, as the Layouts page edits it.</summary>
    sealed class LayoutEdit
    {
        public string Id = "";
        public string Name = "";
        public bool IsDefault;
        /// <summary>Effective values per 1-based hole; an override is written only where it differs from the base hole.</summary>
        public readonly List<(int Hole, int Par, int LengthMeters, string Tee, string Pin)> Values = new();

        public override string ToString() => IsDefault ? $"{Name} ({Id}) - default" : $"{Name} ({Id})";
    }

    /// <summary>A course in the Layouts page's picker.</summary>
    sealed class CoursePick
    {
        public CourseEntry Entry = null!;
        public override string ToString() => $"{Entry.Name} ({Entry.Id})";
    }

    void RefreshLayouts()
    {
        var keep = _layoutCourse?.Id ?? "";
        _layoutCoursePick.Items.Clear();
        foreach (var course in _courses)
        {
            if (course.CourseJson.Holes.Count == 0) continue;
            _layoutCoursePick.Items.Add(new CoursePick { Entry = course });
        }
        var chosen = _layoutCoursePick.Items.Cast<CoursePick>().FirstOrDefault(pick => pick.Entry.Id == keep)
            ?? _layoutCoursePick.Items.Cast<CoursePick>().FirstOrDefault();
        _layoutCoursePick.SelectedItem = chosen;
        // A combo reports its label to screen readers and UI Automation; naming the chosen course in
        // the name is the only way a reader can tell which course this page is about.
        _layoutCoursePick.AccessibleName = chosen == null ? "Course: no course in the library" : "Course: " + chosen.Entry.Name;
        BuildLayoutVariants();
    }

    /// <summary>Read the chosen course's layouts into the page, base holes first.</summary>
    void BuildLayoutVariants()
    {
        _layoutEdits.Clear();
        var entry = (_layoutCoursePick.SelectedItem as CoursePick)?.Entry;
        _layoutCourse = entry;
        if (entry == null)
        {
            _layoutVariantPick.Items.Clear();
            _layoutTable.Rows.Clear();
            _layoutSummary.Text = "No courses in the library to edit.";
            return;
        }

        var baseHoles = entry.CourseJson.GetEffectiveHoles("");
        // A layout may move a tee or basket by map position, yaw or offset. The page shows and writes only
        // par, length, pad and pin, so a course carrying those overrides is edited in the browser editor;
        // saving here would quietly drop the geometry the file already has.
        _layoutUnsupportedFields.Clear();
        foreach (var layout in entry.CourseJson.DefinedLayouts)
        {
            foreach (var hole in layout.Holes)
            {
                AddUnsupportedField("mapTeePosition", hole.MapTeePosition != null);
                AddUnsupportedField("mapBasketPosition", hole.MapBasketPosition != null);
                AddUnsupportedField("teeOffset", hole.TeeOffset != null);
                AddUnsupportedField("basketOffset", hole.BasketOffset != null);
                AddUnsupportedField("teeYawDegrees", hole.TeeYawDegrees != null);
                AddUnsupportedField("basketYawDegrees", hole.BasketYawDegrees != null);
            }
        }
        _layoutSaveButton.Enabled = _layoutUnsupportedFields.Count == 0;
        var baseEdit = new LayoutEdit { Id = "", Name = "Base holes" };
        for (int index = 0; index < baseHoles.Count; index++)
        {
            var hole = baseHoles[index];
            baseEdit.Values.Add((index + 1, hole.Par, hole.LengthMeters, hole.TeeVariant, hole.PinVariant));
        }
        _layoutEdits.Add(baseEdit);

        foreach (var layout in entry.CourseJson.DefinedLayouts)
        {
            var edit = new LayoutEdit
            {
                Id = layout.Id,
                Name = string.IsNullOrEmpty(layout.Name) ? layout.Id : layout.Name,
                IsDefault = layout.IsDefault,
            };
            var effective = entry.CourseJson.GetEffectiveHoles(layout.Id);
            for (int index = 0; index < effective.Count; index++)
            {
                var hole = effective[index];
                edit.Values.Add((index + 1, hole.Par, hole.LengthMeters, hole.TeeVariant, hole.PinVariant));
            }
            // A layout whose file carries geometry but no tee/pin overrides still names what it
            // plays: document layouts are slugged "<tee>-<pin>" and named "<Tee> <Pin>". Read
            // that name, but only when no override carries a tee or pin - a layout that does
            // carry them keeps the base tee on holes the document does not pair, exactly as
            // the file plays them.
            if (layout.Holes.All(hole => hole.TeeVariant is null && hole.PinVariant is null)
                && LayoutTeePinFromIdOrName(layout.Id, layout.Name) is { } named)
            {
                for (int index = 0; index < edit.Values.Count; index++)
                {
                    var value = edit.Values[index];
                    edit.Values[index] = (value.Hole, value.Par, value.LengthMeters, named.Tee, named.Pin);
                }
            }
            _layoutEdits.Add(edit);
        }

        var keep = _layoutVariantPick.SelectedItem?.ToString() ?? "";
        _layoutVariantPick.Items.Clear();
        foreach (var edit in _layoutEdits) _layoutVariantPick.Items.Add(edit);
        var chosen = _layoutEdits.FirstOrDefault(value => value.ToString() == keep) ?? _layoutEdits[0];
        _layoutVariantPick.SelectedItem = chosen;
        ShowLayoutVariant();
        RefreshLayoutHoleCount(baseHoles.Count);
    }

    /// <summary>
    /// The tee and pin a layout's own id or name names ("red-a" / "Red A"), or null when it names
    /// neither. The last two words are the tee word and the pin letter, so "layout-red-b" reads
    /// the same as "red-b".
    /// </summary>
    static (string Tee, string Pin)? LayoutTeePinFromIdOrName(string id, string name)
    {
        foreach (var candidate in new[] { id, name })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var parts = candidate.Split(new[] { '-', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var tee = HolePlan.PadFromWord(parts[^2]);
            var pin = HolePlan.PinForWord(parts[^1]);
            if (tee.Length > 0 && pin.Length > 0) return (tee, pin);
        }
        return null;
    }

    /// <summary>The hole-count control, read from the course rather than typed.</summary>
    void RefreshLayoutHoleCount(int holeCount)
    {
        _layoutHoleCount.SelectedIndex = Math.Clamp(holeCount, 1, HolePlan.MaxHoles) - 1;
        _layoutTrimButton.Enabled = _layoutCourse != null && holeCount > 1;
    }

    /// <summary>How many holes the course shown plays.</summary>
    internal int LayoutHoleCount() => _layoutCourse == null ? 0 : _layoutCourse.CourseJson.GetEffectiveHoles("").Count;

    /// <summary>Drop the holes past a number from the installed course, then read the page back.</summary>
    internal bool TrimLayoutHolesForChecks(int count)
    {
        var entry = _layoutCourse;
        if (entry == null) return false;
        if (!_runner.TrimCourseHoles(entry, count)) return false;
        RefreshState();
        RefreshCourses();
        RefreshLayouts();
        ChooseLayoutCourse(entry.Id);
        return true;
    }

    /// <summary>Every control caption on a page, deepest first - what a check reads instead of a screenshot.</summary>
    static IEnumerable<string> PageTexts(Control page)
    {
        foreach (Control control in page.Controls) if (control.Text.Length > 0) yield return control.Text;
        foreach (Control control in page.Controls)
            foreach (var text in PageTexts(control)) yield return text;
    }

    /// <summary>What the Installed courses rows say. Par is not among them: it depends on the layout.</summary>
    internal IReadOnlyList<string> CourseRowText() => PageTexts(_courseRows).ToList();

    /// <summary>What the Import page says.</summary>
    internal IReadOnlyList<string> ImportPageText() => PageTexts(_studioPanel).ToList();

    /// <summary>What the Course layouts page says.</summary>
    internal IReadOnlyList<string> LayoutPageText() => PageTexts(_layoutTable.Parent!).ToList();

    /// <summary>
    /// The Maps rows as geometry: where the last line of text ends and where the button band starts, per row.
    /// A button band that begins above the last line is the crammed row this fixed.
    /// </summary>
    internal IReadOnlyList<(string Text, int LowestTextBottom, int ButtonsTop)> MapRowGeometry()
    {
        var rows = new List<(string, int, int)>();
        foreach (Control row in _mapRows.Controls)
        {
            var lowest = 0;
            var buttonsTop = int.MaxValue;
            foreach (Control control in row.Controls)
            {
                if (control is Panel) { buttonsTop = control.Location.Y; continue; }
                lowest = Math.Max(lowest, control.Location.Y + control.Height);
            }
            rows.Add(($"text ends {lowest}, buttons from {buttonsTop}", lowest, buttonsTop));
        }
        return rows;
    }

    /// <summary>The Installed courses rows as the same visible text/button bands as the Maps rows.</summary>
    internal IReadOnlyList<(string Text, int LowestTextBottom, int ButtonsTop)> CourseRowGeometry()
    {
        var rows = new List<(string, int, int)>();
        foreach (Control row in _courseRows.Controls)
        {
            var lowest = 0;
            var buttonsTop = int.MaxValue;
            foreach (Control control in row.Controls)
            {
                if (control is Panel) { buttonsTop = control.Location.Y; continue; }
                lowest = Math.Max(lowest, control.Location.Y + control.Height);
            }
            rows.Add(($"text ends {lowest}, buttons from {buttonsTop}", lowest, buttonsTop));
        }
        return rows;
    }

    /// <summary>Every course-row button's actual bounds, including buttons wrapped onto a second line.</summary>
    internal IReadOnlyList<(string Text, int Left, int Top, int Right, int Bottom, int RowWidth, int RowHeight)> CourseRowButtonGeometry()
    {
        var buttons = new List<(string, int, int, int, int, int, int)>();
        foreach (Control row in _courseRows.Controls)
        {
            foreach (Control band in row.Controls)
            {
                if (band is not Panel) continue;
                foreach (Control button in band.Controls)
                {
                    buttons.Add((button.Text, band.Location.X + button.Location.X, band.Location.Y + button.Location.Y,
                        band.Location.X + button.Location.X + button.Width, band.Location.Y + button.Location.Y + button.Height,
                        row.Width, row.Height));
                }
            }
        }
        return buttons;
    }

    /// <summary>
    /// Lay one list row out at this width: every text line wrapped to it, the button band below the last
    /// line, the row tall enough for what the wrapping produced. Heights come from TextRenderer, because an
    /// AutoSize label's height is only right after the control has been laid out.
    /// </summary>
    void LayoutListRow(Panel row, int width)
    {
        if (!_listRows.TryGetValue(row, out var layout)) return;
        var wrap = Math.Max(200, width - 16);
        var y = 6;
        foreach (var line in layout.Lines)
        {
            line.MaximumSize = new Size(wrap, 0);
            line.Location = new Point(8, y);
            y += WrappedTextHeight(line.Text, wrap, line.Font) + 3;
        }
        layout.Buttons.Location = new Point(8, y + 4);
        layout.Buttons.Size = new Size(wrap, 30);
        var buttonX = 0;
        var buttonY = 0;
        const int buttonLineHeight = 30;
        const int buttonGap = 8;
        foreach (Control button in layout.Buttons.Controls)
        {
            if (buttonX > 0 && buttonX + button.Width > wrap)
            {
                buttonX = 0;
                buttonY += buttonLineHeight;
            }
            button.Location = new Point(buttonX, buttonY);
            buttonX += button.Width + buttonGap;
        }
        layout.Buttons.Height = Math.Max(30, buttonY + buttonLineHeight);
        row.Height = layout.Buttons.Location.Y + layout.Buttons.Height + 8;
    }

    static int WrappedTextHeight(string text, int width, Font font)
        => Math.Max(16, TextRenderer.MeasureText(text, font, new Size(width, 0), TextFormatFlags.WordBreak).Height);

    /// <summary>A list row with its button band already in place; text lines are added above the band.</summary>
    ListRow NewListRow()
    {
        var row = new Panel
        {
            Size = new Size(980, 136),
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(8),
            Margin = new Padding(0, 0, 0, 6),
        };
        var layout = new ListRow
        {
            Panel = row,
            Buttons = new Panel
            {
                Location = new Point(8, 110),
                Size = new Size(940, 30),
            },
        };
        row.Controls.Add(layout.Buttons);
        _listRows[row] = layout;
        return layout;
    }

    void AddRowLine(ListRow layout, Label line)
    {
        layout.Lines.Add(line);
        layout.Panel.Controls.Add(line);
    }

    void TrimLayoutHoles()
    {
        var entry = _layoutCourse;
        if (entry == null)
        {
            WriteLine("No course chosen.");
            return;
        }
        int count = _layoutHoleCount.SelectedIndex + 1;
        Run($"trimming '{entry.Id}' to {count} holes", () =>
        {
            if (!TrimLayoutHolesForChecks(count)) return;
            WriteLine($"'{entry.Id}' now plays {count} hole(s).");
        });
    }

    /// <summary>The window's unit choice: feet is what a player reads, metres is what the course file holds.</summary>
    bool UseFeet() => (_units.SelectedItem?.ToString() ?? _state.Settings.Units) == "feet";

    /// <summary>A course file's metres, shown in the unit the header bar picked.</summary>
    int DisplayLength(int meters) => UseFeet() ? (int)Math.Round(meters / 0.3048) : meters;

    /// <summary>A number read off the table, put back into metres for the course file.</summary>
    int StoredLength(int shown) => UseFeet() ? (int)Math.Round(shown * 0.3048) : shown;

    /// <summary>What the hole table says the length column is.</summary>
    string LengthHeader => UseFeet() ? "Length (ft)" : "Length (m)";

    /// <summary>The unit a log line names a length in.</summary>
    string LengthUnit => UseFeet() ? "ft" : "m";

    /// <summary>A tee pad as the player reads it: the colour word, not the variant's internal name.</summary>
    static string TeeWord(string variant)
    {
        var word = HolePlan.StudioWordForPad(variant);
        if (string.IsNullOrEmpty(word)) return variant;
        return char.ToUpperInvariant(word[0]) + word[1..];
    }

    /// <summary>A basket pin as the player reads it: the letter A-E, the same column the web editor's table uses.</summary>
    static string PinLetter(string variant)
    {
        var letter = HolePlan.WordForPin(variant);
        return string.IsNullOrEmpty(letter) ? variant : letter.ToUpperInvariant();
    }

    /// <summary>The pad a colour word plays; a name the file already carries is kept.</summary>
    static string TeeVariantFromWord(string word) => HolePlan.PadFromWord(word) is { Length: > 0 } pad ? pad : word;

    /// <summary>The pin a letter names; a name the file already carries is kept.</summary>
    static string PinVariantFromLetter(string word) => HolePlan.PinForWord(word) is { Length: > 0 } pin ? pin : word;

    /// <summary>Show one variant's holes in the table, with the pad and pin names the game answers to.</summary>
    void ShowLayoutVariant()
    {
        var edit = _layoutVariantPick.SelectedItem as LayoutEdit;
        _layoutTable.Columns["length"].HeaderText = LengthHeader;
        _layoutTable.Rows.Clear();
        if (edit == null) return;

        // The list each drop-down offers is rebuilt, not appended: adding to it every time a variant was
        // shown repeated Default, Blue, Red, Yellow and Black down the list many times over. The tee column
        // lists pad colours and the pin column lists basket letters, which is what a player sees in the
        // web editor's hole & tee table - the variant names stay behind the scenes.
        var teeNames = new List<string>();
        foreach (var name in new[] { "White", "Blue", "Red", "Yellow", "Black" })
            if (!teeNames.Contains(name)) teeNames.Add(name);
        foreach (var hole in edit.Values)
        {
            var word = TeeWord(hole.Tee);
            if (!teeNames.Contains(word)) teeNames.Add(word);
        }
        var pinNames = new List<string> { "A", "B", "C", "D", "E" };
        foreach (var hole in edit.Values)
        {
            var letter = PinLetter(hole.Pin);
            if (!pinNames.Contains(letter)) pinNames.Add(letter);
        }
        foreach (DataGridViewColumn column in _layoutTable.Columns)
        {
            if (column.Name == "tee" || column.Name == "pin")
            {
                var combo = (DataGridViewComboBoxColumn)column;
                combo.Items.Clear();
                foreach (var name in column.Name == "tee" ? teeNames : pinNames) combo.Items.Add(name);
            }
        }

        // Rows come after their cells' list exists, so a value the file carries is never shown against a
        // drop-down that does not hold it - that is what a click on the pin cell ended in.
        foreach (var hole in edit.Values) _layoutTable.Rows.Add(hole.Hole, hole.Par, DisplayLength(hole.LengthMeters), TeeWord(hole.Tee), PinLetter(hole.Pin));
        // The log says what the table shows, in the words a player reads: pad colour and basket letter.
        // A grid cell carries no UIA name for its value, so this line is what a check and a person can read.
        WriteLine("shows " + edit.Name + ": " + string.Join("; ", edit.Values.Select(hole =>
            $"hole {hole.Hole} par {hole.Par} {DisplayLength(hole.LengthMeters)} {LengthUnit} tee {TeeWord(hole.Tee)} pin {PinLetter(hole.Pin)}")));

        _layoutName.Text = edit.Id.Length == 0 ? "" : edit.Name;
        _layoutId.Text = edit.Id;
        _layoutDefault.Checked = edit.IsDefault;
        _layoutVariantPick.AccessibleName = "Layout: " + edit.Name;
        UpdateLayoutSummary();
    }

    /// <summary>
    /// Say what the variant shown does. A cell edit calls this and nothing else: rebuilding the rows while a
    /// drop-down is still open took the window down, so editing a hole leaves the table standing.
    /// </summary>
    void UpdateLayoutSummary()
    {
        var edit = _layoutVariantPick.SelectedItem as LayoutEdit;
        if (edit == null) return;
        _layoutSummary.Text = edit.Id.Length == 0
            ? "the base holes every layout falls back to"
            : _layoutUnsupportedFields.Count > 0
                ? $"{_layoutUnsupportedFields.Count} hole(s) override the base; these layouts also move tees and baskets ({string.Join(", ", _layoutUnsupportedFields)}) - Save is refused here, edit them in the browser editor"
                : $"{OverridesFromBase(edit)} hole(s) override the base";
        if (_layoutUnsupportedFields.Count > 0)
        {
            _layoutSummary.Text = $"these layouts move tees and baskets ({string.Join(", ", _layoutUnsupportedFields)}) - Save is closed here; edit them in the browser editor";
        }
    }

    void AddUnsupportedField(string field, bool carried)
    {
        if (carried && !_layoutUnsupportedFields.Contains(field)) _layoutUnsupportedFields.Add(field);
    }

    /// <summary>The override fields the chosen course carries that this page cannot write.</summary>
    internal IReadOnlyList<string> LayoutUnsupportedFields() => _layoutUnsupportedFields;

    /// <summary>Whether Save may write the chosen course at all.</summary>
    internal bool LayoutSaveAllowed() => _layoutSaveButton.Enabled;

    /// <summary>How many entries a hole drop-down offers - one per name, never a name repeated.</summary>
    internal int LayoutDropDownCount(string column) => ((DataGridViewComboBoxColumn)_layoutTable.Columns[column]).Items.Count;

    /// <summary>Whether a hole drop-down offers this name.</summary>
    internal bool LayoutDropDownHas(string column, string name) => ((DataGridViewComboBoxColumn)_layoutTable.Columns[column]).Items.Contains(name);

    /// <summary>What a hole drop-down offers, in order.</summary>
    internal IReadOnlyList<string> LayoutDropDownItems(string column) =>
        ((DataGridViewComboBoxColumn)_layoutTable.Columns[column]).Items.Cast<object>().Select(item => item.ToString() ?? "").ToList();

    /// <summary>The unit the length column says it is in.</summary>
    internal string LayoutLengthHeader() => _layoutTable.Columns["length"].HeaderText;

    /// <summary>What a hole's cell shows, in the unit the header bar picked.</summary>
    internal string LayoutCellText(int holeNumber, string column)
        => _layoutTable.Rows[holeNumber - 1].Cells[column].Value?.ToString() ?? "";

    /// <summary>The tab texts, in order.</summary>
    internal IReadOnlyList<string> TabCaptions() => _tabs.TabPages.Cast<TabPage>().Select(page => page.Text).ToList();

    // Test seam for the Import page's document-layout choice. It calls the same seed method as
    // LoadDocument, including the checkbox state, rather than maintaining a second layout list.
    internal void PlanDocumentForChecks(StudioDocument document, bool includeAll)
    {
        _includeDocumentLayouts.Checked = includeAll;
        PlanFromDocument(document);
    }

    internal IReadOnlyList<string> ImportDraftLayoutIds() => _draft.LayoutPlans.Keys.ToList();

    /// <summary>Re-show the variant on the table, the way picking it again does.</summary>
    internal void RefreshLayoutView() => ShowLayoutVariant();

    /// <summary>Choose the header bar's unit, for the offline checks.</summary>
    internal void SetUnits(string units) => _units.SelectedItem = units;

    /// <summary>How many holes of a variant differ from the base holes, which is what gets written.</summary>
    int OverridesFromBase(LayoutEdit edit)
    {
        var baseEdit = _layoutEdits.Count > 0 ? _layoutEdits[0] : null;
        if (baseEdit == null) return 0;
        return edit.Values.Count(hole =>
            baseEdit.Values[hole.Hole - 1].Par != hole.Par ||
            baseEdit.Values[hole.Hole - 1].LengthMeters != hole.LengthMeters ||
            !string.Equals(baseEdit.Values[hole.Hole - 1].Tee, hole.Tee, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(baseEdit.Values[hole.Hole - 1].Pin, hole.Pin, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Copy what the table shows into the variant being edited.</summary>
    void CaptureLayoutCell(int rowIndex)
    {
        var edit = _layoutVariantPick.SelectedItem as LayoutEdit;
        if (edit == null || rowIndex < 0 || rowIndex >= edit.Values.Count) return;
        var row = _layoutTable.Rows[rowIndex];
        var hole = edit.Values[rowIndex];

        int par = hole.Par;
        if (row.Cells["par"].Value != null && int.TryParse(row.Cells["par"].Value.ToString(), out var parsedPar) && parsedPar is >= 1 and <= 8) par = parsedPar;
        int length = hole.LengthMeters;
        if (row.Cells["length"].Value != null && int.TryParse(row.Cells["length"].Value.ToString(), out var parsedLength) && parsedLength is >= 1 and <= 2000) length = StoredLength(parsedLength);
        // The cells read pad colours and basket letters; the variant name the course file holds is put back
        // here, so the saved JSON still names what the game's baskets answer to.
        var tee = TeeVariantFromWord(row.Cells["tee"].Value?.ToString() ?? TeeWord(hole.Tee));
        var pin = PinVariantFromLetter(row.Cells["pin"].Value?.ToString() ?? PinLetter(hole.Pin));
        edit.Values[rowIndex] = (hole.Hole, par, length, tee, pin);
        // The row is left standing - the drop-down the person just used is still open. Only the count is
        // recomputed, and the cell keeps showing the number in the unit the header chose.
        row.Cells["length"].Value = DisplayLength(length);
        WriteLine($"hole {hole.Hole}: par {par} {DisplayLength(length)} {LengthUnit} tee {TeeWord(tee)} pin {PinLetter(pin)}");
        UpdateLayoutSummary();
    }

    /// <summary>
    /// The layouts in this page as the repo's hole &amp; tee CSV - the same face the web editor's table and
    /// `Tools/CourseLayouts.cjs csv-out` write: pad colour words, basket letters A-E, par. Several layouts
    /// get the leading `layout` column; one layout, or a course with none yet, is written without it.
    /// </summary>
    internal string LayoutCsvText()
    {
        var defined = _layoutEdits.Where(edit => edit.Id.Length > 0).ToList();
        var shown = _layoutVariantPick.SelectedItem as LayoutEdit;
        var blocks = defined.Count > 1 ? defined : new List<LayoutEdit> { shown ?? defined.FirstOrDefault()! };
        var multi = blocks.Count > 1;
        var lines = new List<string> { multi ? "layout,pos,hole,pad,pin,par" : "pos,hole,pad,pin,par" };
        foreach (var edit in blocks)
        {
            var label = multi ? (edit.Id.Length > 0 ? edit.Id : edit.Name) : "";
            foreach (var hole in edit.Values)
            {
                var parts = new List<string>
                {
                    hole.Hole.ToString(),
                    "",
                    TeeWord(hole.Tee).ToLowerInvariant(),
                    PinLetter(hole.Pin).ToLowerInvariant(),
                    hole.Par.ToString(),
                };
                if (multi) parts.Insert(0, label);
                lines.Add(string.Join(",", parts));
            }
        }
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>
    /// Read the repo's hole &amp; tee CSV onto the layouts in this page. Rows carrying a layout label land on
    /// the layout of that id or name; rows without one land on the layout shown. A tee level the game has no
    /// pad for and a row for a hole the course does not have are reported, not guessed.
    /// </summary>
    internal int ImportLayoutCsv(string text)
    {
        var shown = _layoutVariantPick.SelectedItem as LayoutEdit;
        var plan = HolePlan.ParseCsv(text, shown?.Id ?? "");
        foreach (var problem in plan.Problems) WriteLine("that CSV: " + problem);
        if (plan.Holes.Count == 0 && plan.Layouts.Count == 0)
        {
            WriteLine("that CSV held no rows this course can use");
            return 0;
        }

        int applied = 0;
        if (plan.Holes.Count > 0 && shown != null) applied += ApplyCsvRows(shown, plan);
        foreach (var other in plan.Layouts)
        {
            var edit = _layoutEdits.FirstOrDefault(value =>
                value.Id.Equals(other.LayoutId, StringComparison.OrdinalIgnoreCase)
                || value.Name.Equals(other.LayoutId, StringComparison.OrdinalIgnoreCase));
            if (edit is null)
            {
                WriteLine($"no layout named '{other.LayoutId}' on this course - its rows were not applied");
                continue;
            }
            applied += ApplyCsvRows(edit, other);
        }
        WriteLine(applied > 0 ? $"{applied} hole(s) read from the CSV onto this course's layouts; Save writes them" : "nothing was applied");
        ShowLayoutVariant();
        return applied;
    }

    /// <summary>One layout's rows from a parsed CSV. Lengths are not in that CSV, so they stay as they are.</summary>
    int ApplyCsvRows(LayoutEdit target, HolePlan plan)
    {
        int applied = 0;
        foreach (var entry in plan.Holes)
        {
            int index = entry.Key - 1;
            if (index < 0 || index >= target.Values.Count)
            {
                WriteLine($"hole {entry.Key} is not on this course - its row was not applied");
                continue;
            }
            var hole = target.Values[index];
            var tee = hole.Tee;
            if (entry.Value.PadChoice.Length > 0) tee = entry.Value.PadChoice;
            else if (entry.Value.TeeLevel.Length > 0)
                WriteLine($"hole {entry.Key}: tee level '{entry.Value.TeeLevel}' has no pad the game plays - its pad stayed {TeeWord(hole.Tee)}");
            var pin = entry.Value.PinWord.Length > 0 ? PinVariantFromLetter(entry.Value.PinWord) : hole.Pin;
            target.Values[index] = (hole.Hole, entry.Value.Par ?? hole.Par, hole.LengthMeters, tee, pin);
            applied++;
        }
        return applied;
    }

    void SaveLayoutCsv()
    {
        var course = _layoutCourse;
        var dialog = new SaveFileDialog
        {
            FileName = (course?.Id ?? "course") + "-layouts.csv",
            Filter = "Hole & tee table CSV (*.csv)|*.csv|All files (*.*)|*.*",
            Title = "Save the layouts as a hole & tee table",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllText(dialog.FileName, LayoutCsvText());
        WriteLine($"wrote {dialog.FileName}");
    }

    void LoadLayoutCsv()
    {
        var dialog = new OpenFileDialog { Filter = "Hole & tee table CSV (*.csv)|*.csv|All files (*.*)|*.*", Title = "Load a hole & tee table onto this course's layouts" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            ImportLayoutCsv(File.ReadAllText(dialog.FileName));
        }
        catch (Exception error)
        {
            WriteLine("That CSV was not read: " + error.Message);
        }
    }

    internal bool AddLayoutVariant(string id, string name)
    {
        var current = _layoutVariantPick.SelectedItem as LayoutEdit;
        if (current == null) { WriteLine("No layout shown to copy."); return false; }
        id = id.Trim();
        name = name.Trim();
        if (id.Length == 0) { WriteLine("A new layout needs an id, like red-b."); return false; }
        if (id.Any(c => !((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '-' or '_' or '.')))
        {
            WriteLine("A layout id is letters, digits, dot, dash or underscore: " + id);
            return false;
        }
        if (_layoutEdits.Any(edit => string.Equals(edit.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            WriteLine("This course already has a layout called " + id + ".");
            return false;
        }
        var added = new LayoutEdit { Id = id, Name = name.Length > 0 ? name : id };
        added.Values.AddRange(current.Values);
        _layoutEdits.Add(added);
        _layoutVariantPick.Items.Add(added);
        _layoutVariantPick.SelectedItem = added;
        WriteLine($"'{id}' added as a copy of '{current.Name}'. Nothing is written until you save.");
        return true;
    }

    internal bool RemoveLayoutVariant(string id)
    {
        var edit = _layoutEdits.FirstOrDefault(value => value.Id == id);
        if (edit == null || edit.Id.Length == 0) { WriteLine("The base holes are not a layout; they stay."); return false; }
        _layoutEdits.Remove(edit);
        _layoutVariantPick.Items.Remove(edit);
        _layoutVariantPick.SelectedItem = _layoutVariantPick.Items.Count > 0 ? _layoutVariantPick.Items[0] : null;
        WriteLine($"'{edit.Id}' dropped from this page. Nothing is written until you save.");
        return true;
    }

    internal bool MakeDefaultVariant(string id)
    {
        var edit = _layoutEdits.FirstOrDefault(value => value.Id == id);
        if (edit == null || edit.Id.Length == 0) { WriteLine("The base holes are not a layout; pick a layout to make default."); return false; }
        foreach (var other in _layoutEdits) other.IsDefault = ReferenceEquals(other, edit);
        _layoutDefault.Checked = true;
        ShowLayoutVariant();
        WriteLine($"'{edit.Id}' is marked default. Nothing is written until you save.");
        return true;
    }

    /// <summary>Change one hole of the variant shown now; values that equal the base hole write no override.</summary>
    internal bool SetLayoutHole(int holeNumber, int? par, int? lengthMeters, string? tee, string? pin)
    {
        var edit = _layoutVariantPick.SelectedItem as LayoutEdit;
        if (edit == null || holeNumber < 1 || holeNumber > edit.Values.Count) return false;
        var hole = edit.Values[holeNumber - 1];
        var next = (hole.Hole,
            par ?? hole.Par,
            lengthMeters ?? hole.LengthMeters,
            string.IsNullOrEmpty(tee) ? hole.Tee : tee,
            string.IsNullOrEmpty(pin) ? hole.Pin : pin);
        edit.Values[holeNumber - 1] = next;
        ShowLayoutVariant();
        return true;
    }

    /// <summary>Choose the course and variant the page edits, for the offline checks and the keyboard.</summary>
    internal void ChooseLayoutCourse(string id)
    {
        var pick = _layoutCoursePick.Items.Cast<CoursePick>().FirstOrDefault(choice => choice.Entry.Id == id);
        if (pick == null) return;
        _layoutCoursePick.SelectedItem = pick;
        BuildLayoutVariants();
    }

    internal void ChooseLayoutVariant(string id)
    {
        var edit = _layoutEdits.FirstOrDefault(value => value.Id == id);
        if (edit != null) _layoutVariantPick.SelectedItem = edit;
    }

    /// <summary>The layout file the page would write, for the offline checks.</summary>
    internal string LayoutJsonForChecks() => BuildLayoutJson();

    /// <summary>The names the Layouts page offers, in order.</summary>
    internal IReadOnlyList<string> LayoutCourseNames() => _layoutCoursePick.Items.Cast<CoursePick>().Select(pick => pick.Entry.Name).ToList();

    /// <summary>The variants the page holds for the chosen course, base holes first.</summary>
    internal IReadOnlyList<string> LayoutVariantNames() => _layoutEdits.Select(edit => edit.ToString()).ToList();

    void SetDefaultFlag()
    {
        var edit = _layoutVariantPick.SelectedItem as LayoutEdit;
        if (edit == null || edit.Id.Length == 0) return;
        if (_layoutDefault.Checked)
        {
            foreach (var other in _layoutEdits) other.IsDefault = ReferenceEquals(other, edit);
        }
        else
        {
            edit.IsDefault = false;
        }
        ShowLayoutVariant();
    }

    /// <summary>The layout file Set-CourseLayouts.ps1 reads: overrides only where a variant differs from the base.</summary>
    internal string BuildLayoutJson()
    {
        var baseEdit = _layoutEdits.Count > 0 ? _layoutEdits[0] : null;
        if (baseEdit == null) return "{\"layouts\":[]}";

        var array = new JsonArray();
        foreach (var edit in _layoutEdits.Skip(1))
        {
            var holesNode = new JsonObject();
            for (int index = 0; index < edit.Values.Count; index++)
            {
                var hole = edit.Values[index];
                var baseHole = baseEdit.Values[index];
                var overrideNode = new JsonObject();
                if (hole.Par != baseHole.Par) overrideNode["par"] = hole.Par;
                if (hole.LengthMeters != baseHole.LengthMeters) overrideNode["lengthMeters"] = hole.LengthMeters;
                if (!string.Equals(hole.Tee, baseHole.Tee, StringComparison.OrdinalIgnoreCase)) overrideNode["teeVariant"] = hole.Tee;
                if (!string.Equals(hole.Pin, baseHole.Pin, StringComparison.OrdinalIgnoreCase)) overrideNode["pinVariant"] = hole.Pin;
                if (overrideNode.Count > 0) holesNode[hole.Hole.ToString()] = overrideNode;
            }
            var layoutNode = new JsonObject { ["id"] = edit.Id, ["name"] = edit.Name, ["default"] = edit.IsDefault };
            layoutNode["holes"] = holesNode;
            array.Add(layoutNode);
        }
        return new JsonObject { ["layouts"] = array }.ToString();
    }

    void SaveLayoutVariants()
    {
        var entry = _layoutCourse;
        if (entry == null) { WriteLine("No course chosen."); return; }
        if (_layoutUnsupportedFields.Count > 0)
        {
            WriteLine($"'{entry.Name}' layouts move tees and baskets by {string.Join(", ", _layoutUnsupportedFields)}, which this page does not write. Use the browser editor for those, or the course would lose its positions.");
            return;
        }
        var path = Path.Combine(Path.GetTempPath(), "dgm-course-studio-layouts-" + entry.Id + ".json");
        File.WriteAllText(path, BuildLayoutJson());
        Run("writing layouts", () =>
        {
            var wrote = _runner.SetCourseLayouts(entry, path);
            ReloadLibrary();
            try { File.Delete(path); } catch (IOException) { }
            if (!wrote) WriteLine("The course was not changed.");
        });
    }

    /// <summary>The layout variants this page holds, for the offline checks.</summary>
    internal IReadOnlyList<(string Id, string Name, bool IsDefault, int Overrides)> LayoutEditRows()
    {
        var rows = new List<(string Id, string Name, bool IsDefault, int Overrides)>();
        foreach (var edit in _layoutEdits.Skip(1)) rows.Add((edit.Id, edit.Name, edit.IsDefault, OverridesFromBase(edit)));
        return rows;
    }

    /// <summary>The tab whose row page the keyboard scrolls: 0 Courses, 1 Maps, 2 Layouts, 3 Import.</summary>
    internal int ActiveTabIndex() => _tabs.SelectedTab == _coursesPage ? 0 : _tabs.SelectedTab == _mapsPage ? 1 : _tabs.SelectedTab == _layoutsPage ? 2 : 3;

    /// <summary>
    /// A row's button, as wide as its own rendered text: counting characters is short at a large Windows
    /// scale setting, which is how "Open folder" ended up cut off.
    /// </summary>
    Button RowButton(string text, EventHandler handler)
    {
        var button = new Button { Text = text, MinimumSize = new Size(96, 26) };
        button.Size = new Size(Math.Max(96, TextRenderer.MeasureText(text, button.Font, new Size(0, 26), TextFormatFlags.NoPrefix).Width + 22), 26);
        button.Click += handler;
        return button;
    }

    void Run(string what, Action action)
    {
        if (_busy)
        {
            WriteLine("One script runs at a time; wait for it or press Cancel.");
            return;
        }
        _busy = true;
        _cancel.Enabled = true;
        SetPagesEnabled(false);
        WriteLine($"{what}…");
        // The script runs off the UI thread so the log streams live and Cancel is reachable while it
        // runs; every answer comes back to the window through OnUi.
        Task.Run(() =>
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                WriteLine("Stopped: " + error.Message);
            }
            finally
            {
                OnUi(() =>
                {
                    _busy = false;
                    _cancel.Enabled = false;
                    SetPagesEnabled(true);
                });
            }
        });
    }

    /// <summary>Run on the window's thread, from wherever a script finished.</summary>
    void OnUi(Action action)
    {
        if (_tabs.InvokeRequired) BeginInvoke(action);
        else action();
    }

    /// <summary>Nothing on the pages is clickable while a script runs.</summary>
    void SetPagesEnabled(bool enabled)
    {
        foreach (TabPage page in _tabs.TabPages)
        {
            foreach (Control control in page.Controls) SetControlEnabled(control, enabled);
        }
        _cancel.Enabled = !enabled;
    }

    void SetControlEnabled(Control control, bool enabled)
    {
        if (control is not TableLayoutPanel && control is not FlowLayoutPanel && control is not Panel)
            control.Enabled = enabled;
        foreach (Control child in control.Controls) SetControlEnabled(child, enabled);
    }

    void OnDragEnter(object? sender, DragEventArgs e)
    {
        // The window accepts drops; Windows shows the copy cursor for what AllowDrop accepts, and the
        // drop handler itself refuses anything that is not a course file or an archive.
        _ = DroppedFiles(e).Any(IsDroppable);
    }
    void OnDragDrop(object? sender, DragEventArgs e)
    {
        var picked = DroppedFiles(e).FirstOrDefault(IsDroppable);
        if (picked == null)
        {
            WriteLine("Only a GlideLine course file (.json) or a map file / pallet archive (.zip) can be dropped here.");
            return;
        }
        HandleDroppedFile(picked);
    }

    static List<string> DroppedFiles(DragEventArgs e)
    {
        if (e.Data is null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return new List<string>();
        return (e.Data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>()).ToList();
    }

    static bool IsDroppable(string path) =>
        path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>A dropped file is read exactly as choosing it is.</summary>
    void HandleDroppedFile(string path)
    {
        if (_radioPallet.Checked)
        {
            if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                WriteLine("The BONELAB page takes a pallet ZIP, or the folder you extracted it into.");
                return;
            }
            LoadPallet(path);
            return;
        }
        LoadDocument(path);
    }

    void InstallMapFile(string? chosen = null)
    {
        var path = chosen;
        if (string.IsNullOrEmpty(path))
        {
            var dialog = new OpenFileDialog { Filter = "Map file ZIP (*.zip)|*.zip|All files (*.*)|*.*", Title = "Choose a map file ZIP" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            path = dialog.FileName;
        }
        Run("installing the map file", () =>
        {
            var conflicts = CourseConflictNames(path!);
            var overwrite = conflicts.Count == 0 || Confirm(
                $"The library already holds {string.Join(", ", conflicts)}.\nReplace them?\nLibrary: {_state.DataFolder}",
                "Overwrite these courses?");
            if (!overwrite)
            {
                WriteLine("Nothing was installed.");
                return;
            }
            var installed = _runner.InstallMapFile(path!, overwrite);
            ReloadLibrary();
            foreach (var entry in installed) WriteLine($"{entry.Name} installed: {entry.SummaryLine(_state.Settings.Units == "feet")}");
        });
    }

    /// <summary>The course ids this zip would write onto files the library already holds, so the
    /// install can ask to replace them instead of failing. Reads the manifest the way the
    /// installer does: the <c>files</c> list (Data/&lt;id&gt;.json), the <c>courseIds</c> of a
    /// multi-layout map file, and the manifest <c>id</c> - the <c>courses</c> shape some older
    /// drafts used is kept as a fallback.</summary>
    List<string> CourseConflictNames(string zipPath)
    {
        try
        {
            ImportRunner.ReadZipHeader(zipPath);
            using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
            var entry = archive.Entries.FirstOrDefault(candidate => Path.GetFileName(candidate.FullName) == "manifest.json");
            if (entry == null) return new List<string>();
            var manifest = System.Text.Json.JsonDocument.Parse(new System.IO.StreamReader(entry.Open()).ReadToEnd()).RootElement;
            var ids = new List<string>();
            if (manifest.TryGetProperty("files", out var files) && files.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var item in files.EnumerateArray())
                    if (LibraryState.ReadString(item, "path").StartsWith("Data/", StringComparison.OrdinalIgnoreCase) ||
                        LibraryState.ReadString(item, "path").StartsWith("Courses/", StringComparison.OrdinalIgnoreCase))
                        ids.Add(Path.GetFileNameWithoutExtension(LibraryState.ReadString(item, "path")));
            if (manifest.TryGetProperty("courseIds", out var idList) && idList.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var item in idList.EnumerateArray())
                    if (item.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrEmpty(item.GetString())) ids.Add(item.GetString()!);
            if (!string.IsNullOrEmpty(LibraryState.ReadString(manifest, "id"))) ids.Add(LibraryState.ReadString(manifest, "id"));
            if (manifest.TryGetProperty("courses", out var courses) && courses.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var item in courses.EnumerateArray()) ids.Add(Path.GetFileNameWithoutExtension(LibraryState.ReadString(item, "file")));
            return ids.Where(id => !string.IsNullOrEmpty(id) && File.Exists(Path.Combine(_state.DataFolder, id + ".json")))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception error)
        {
            WriteLine(error.Message);
            return new List<string>();
        }
    }

    void ExportZip(CourseEntry entry)
    {
        var dialog = new SaveFileDialog
        {
            FileName = entry.Id + ".zip",
            Filter = "Map file ZIP (*.zip)|*.zip",
            Title = "Export this course as a map file",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var answer = entry.HasImportedMap
            ? ExportPrompt.Ask(this, "This course carries an imported map. Where may its assets be shared? "
                + "(Its mod page URL, or a written permission record.) - and who is the author to credit?")
            : new ExportAnswer("", "");
        if (entry.HasImportedMap && string.IsNullOrWhiteSpace(answer.Permission))
        {
            WriteLine("The export was not run: an imported map needs a permission source named.");
            return;
        }
        Run("exporting", () => _runner.ExportZip(entry, dialog.FileName, answer.Permission, answer.Author));
    }

    /// <summary>Rebuild an installed course from a GlideLine JSON document the person picks:
    /// edit the document, then press this and choose its file. The layouts are read back from
    /// the installed course and re-applied, so the person changes the map and nothing else.
    /// The picker starts on the document this course was installed from, when one is recorded.</summary>
    void RebuildFromJson(CourseEntry entry)
    {
        var recorded = ImportLedger.Find(_state, entry.Id)?.StudioDocument ?? "";
        var dialog = new OpenFileDialog
        {
            Filter = "GlideLine course document (*.dgcourse.json)|*.dgcourse.json|JSON files (*.json)|*.json|All files (*.*)|*.*",
            Title = "Choose a JSON course document to rebuild from",
        };
        // Pre-select only a recorded file that is itself a Studio document: a recorded plain .json is
        // the generated course file, and opening the picker on it makes it look like the source file.
        if (StudioDocument.IsStudioDocumentFile(recorded))
        {
            dialog.FileName = recorded;
            WriteLine($"Rebuilding '{entry.Id}' from the recorded source document '{recorded}' (pre-selected in the picker).");
        }
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var path = dialog.FileName;
        var document = StudioDocument.ResolveRebuildDocument(path, recorded, entry.Id);
        if (!document.IsStudioDocument)
        {
            WriteLine($"'{path}' is not a GlideLine Studio course document.");
            foreach (var problem in document.Problems) WriteLine(problem);
            if (!string.IsNullOrEmpty(recorded) && File.Exists(recorded))
                WriteLine($"This course was built from '{recorded}'; choose that .dgcourse.json file.");
            return;
        }
        if (!string.IsNullOrEmpty(document.FallbackPickedPath))
            WriteLine($"'{Path.GetFileName(document.FallbackPickedPath)}' is the installed course file, not the Studio source, so rebuilding from the recorded source document '{document.FilePath}' instead.");
        path = document.FilePath;
        _document = document;
        _documentPath.Text = path;
        _draft = new ConversionDraft
        {
            DocumentPath = path,
            CourseId = entry.Id,
            CourseName = entry.Name,
            BaseCourse = string.IsNullOrEmpty(entry.BaseCourse) ? "MinokaSprings" : entry.BaseCourse,
            ConvertAllLayouts = true,
            MergeIntoOneCourse = true,
        };
        if (!RecoverInstalledLayouts(entry.Id, document)) return;
        _draft.WaterDrop = double.TryParse(_waterDrop.Text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var drop) && drop >= 0 && drop <= 20 ? drop : 5;
        _draft.PlanLayoutId = _draft.EditedLayoutId;
        Run("rebuilding from JSON", () =>
        {
            var built = _runner.BuildMap(_draft);
            ReloadLibrary();
            WriteLine(built.Problem.Length > 0 ? built.Problem : $"{built.Id} validates.");
        });
    }

    void RemoveCourse(CourseEntry entry)
    {
        if (!Confirm($"Remove '{entry.Name}' ({entry.Id})?\nFiles:\n  {string.Join("\n  ", entry.FilesToRemove)}\nThe library keeps every other course.", "Remove this course?")) return;
        Run("removing", () =>
        {
            _runner.RemoveCourse(entry);
            ReloadLibrary();
        });
    }

    void RemoveMap(MapEntry map)
    {
        if (!Confirm($"Remove the bundle '{map.BundlePath}'?\nNo course plays it. It is backed up first, and every course file is kept.", "Remove this bundle?")) return;
        Run("removing bundle", () =>
        {
            _runner.RemoveMap(map);
            ReloadLibrary();
        });
    }

    bool Confirm(string text, string title) =>
        MessageBox.Show(this, text, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK;

    void ChooseDocument()
    {
        var dialog = new OpenFileDialog { Filter = "GlideLine course document (*.dgcourse.json)|*.dgcourse.json|JSON files (*.json)|*.json|All files (*.*)|*.*", Title = "Choose a GlideLine course file" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        LoadDocument(dialog.FileName);
    }

    void LoadDocument(string path)
    {
        // A finished map file chosen here skips steps 3-5: it already carries its own course JSON
        // and layouts, so it goes straight to Install.
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            _documentPath.Text = path;
            _probeLine.Text = "A map file ZIP - it carries its own course JSON and layouts, so it installs as it is.";
            InstallMapFile(path);
            return;
        }

        var document = StudioDocument.Read(path);
        _document = document;
        _documentPath.Text = path;
        _probeLine.Text = document.ProbeLine;
        foreach (var problem in document.Problems) WriteLine(problem);
        if (!document.IsStudioDocument)
        {
            _preview.Image = null;
            RefreshImportControls();
            return;
        }
        if (_courseId.Text.Length == 0) _courseId.Text = document.DocumentId.Length > 0 ? document.DocumentId : Path.GetFileNameWithoutExtension(path);
        if (_courseName.Text.Length == 0) _courseName.Text = document.Name;
        _draft.DocumentPath = path;
        _cardImage = "";
        // The document's own holes are installed as they are - game hole N plays Studio hole N, each with
        // the tee, pin, length and par the document carries. The layout choice includes every document
        // layout unless the person explicitly asks for only the active one.
        PlanFromDocument(document);
        DrawPreview();
        RefreshImportControls();
    }

    void OpenLink(string url, string what)
    {
        _runner.Scripts.OpenUrl(url);
        WriteLine("opened " + what + " in the browser: " + url);
    }

    void DrawPreview()
    {
        var document = _document;
        if (document == null || !document.IsStudioDocument) return;
        var node = _state.NodeExe;
        if (string.IsNullOrEmpty(node))
        {
            WriteLine("No node on this machine, so the preview cannot be drawn.");
            return;
        }
        var script = _state.FindScript("RenderGlideLineTopDown.cjs");
        if (!File.Exists(script))
        {
            WriteLine("RenderGlideLineTopDown.cjs is not installed, so the preview cannot be drawn.");
            return;
        }
        var bmp = Path.Combine(_runner.StagingRoot, "preview.bmp");
        Directory.CreateDirectory(_runner.StagingRoot);
        var result = _runner.Scripts.Run(node, new[] { script, document.FilePath, bmp });
        if (!result.RanClean || !File.Exists(bmp))
        {
            WriteLine("The preview render did not produce a picture.");
            return;
        }
        var png = Path.Combine(_runner.StagingRoot, "preview.png");
        CardImage.BmpToPng(bmp, png);
        using var stream = new FileStream(png, FileMode.Open, FileAccess.Read);
        _preview.Image?.Dispose();
        _preview.Image = new Bitmap(Image.FromStream(stream));
        _cardImage = "";
        WriteLine("Preview drawn from the document; it becomes the card when the course is installed.");
    }

    /// <summary>
    /// Choose a PNG picture to be this course's selector card. The file is read here and shown, and copied
    /// into the course library with the course when Install runs; the card it replaces is backed up first.
    /// </summary>
    void ImportCardImage()
    {
        if (_document is null || !_document.IsStudioDocument)
        {
            WriteLine("Choose a GlideLine course file first - the card is installed with the course.");
            return;
        }
        var dialog = new OpenFileDialog { Filter = "Card picture (*.png)|*.png|All files (*.*)|*.*", Title = "Choose a PNG picture for the course card" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using var stream = new FileStream(dialog.FileName, FileMode.Open, FileAccess.Read);
            using var picture = Image.FromStream(stream);
            _preview.Image?.Dispose();
            _preview.Image = new Bitmap(picture);
            _cardImage = dialog.FileName;
            WriteLine($"card picture chosen: {Path.GetFileName(dialog.FileName)} - Install copies it into the course library.");
        }
        catch (Exception error)
        {
            WriteLine($"That PNG was not read: {error.Message}");
        }
    }

    /// <summary>The single Install button: it does whatever the How it plays choice says.</summary>
    void InstallChosen()
    {
        if (_playBuild.Checked) BuildMap();
        else PortLayout();
    }

    void PortLayout()
    {
        var document = _document;
        if (document == null || !document.IsStudioDocument)
        {
            WriteLine("Choose a GlideLine course file first.");
            return;
        }
        var courseId = _draft.DefaultCourseId();
        var exists = File.Exists(Path.Combine(_state.DataFolder, courseId + ".json"));
        var keepLayouts = false;
        if (exists)
        {
            var choice = AskUpdate(courseId);
            if (choice == null)
            {
                WriteLine("Nothing was changed.");
                return;
            }
            if (choice.NewId.Length > 0)
            {
                if (File.Exists(Path.Combine(_state.DataFolder, choice.NewId + ".json")))
                {
                    WriteLine($"'{choice.NewId}' is already installed; choose another id or cancel the update.");
                    return;
                }
                _courseId.Text = choice.NewId;
            }
            keepLayouts = choice.KeepLayouts;
            if (keepLayouts && !RecoverInstalledLayouts(courseId, document)) return;
            if (!keepLayouts) PlanFromDocument(document);
        }
        DraftFromWindow();
        foreach (var plan in _draft.OrderedPlans(document))
        {
            var problems = plan.ValidateAgainst(document);
            if (problems.Count > 0)
            {
                foreach (var line in problems) WriteLine($"Layout '{plan.LayoutId}' is not playable: " + line);
                return;
            }
        }
        if (keepLayouts && _draft.LayoutPlans.Values.Any(plan => plan.InstalledCourse))
        {
            WriteLine("Keeping every installed layout is only safe on a built-map update. Choose Build the GlideLine map, or Use the document's layouts for this port.");
            return;
        }
        Run(exists ? "updating the course's holes, tee pads, pins, card and par" : "installing the course's layout", () =>
        {
            var entry = _runner.PortLayout(_draft);
            if (_cardImage.Length > 0) _runner.InstallCardImage(_cardImage, entry);
            ReloadLibrary();
            WriteLine(entry.Problem.Length > 0 ? entry.Problem : $"{entry.Id} validates.");
        });
    }

    /// <summary>
    /// The plan from the document as it stands: game hole N plays Studio hole N, with the tee, pin, length
    /// and par the document carries. This is what Install writes; the Course layouts page edits them after.
    /// </summary>
    void PlanFromDocument(StudioDocument document)
    {
        var baseLayout = document.Layouts.FirstOrDefault(layout => layout.Id == document.ActiveLayout) ?? document.Layouts.FirstOrDefault();
        var includeAll = _includeDocumentLayouts.Checked;
        var ids = includeAll
            ? document.Layouts.Select(layout => layout.Id).ToList()
            : new List<string> { baseLayout?.Id ?? "" };
        _draft.LayoutPlans.Clear();
        foreach (var id in ids.Where(id => !string.IsNullOrEmpty(id)))
            _draft.LayoutPlans[id] = HolePlan.FromDocument(document, id, document.Holes.Count);
        _draft.EditedLayoutId = baseLayout?.Id ?? _draft.LayoutPlans.Keys.FirstOrDefault() ?? "";
        _draft.ConvertAllLayouts = includeAll && document.Layouts.Count > 1;
    }

    /// <summary>
    /// Keep your current layouts: every installed layout is read back with CourseLayouts.cjs export
    /// and re-applied to the new document. Custom ids and remaps stay; anything the new document
    /// cannot supply stops the update instead of replacing it with a guessed fallback.
    /// </summary>
    bool RecoverInstalledLayouts(string courseId, StudioDocument document)
    {
        var recovered = _runner.RecoverInstalledLayout(courseId, _documentPath.Text);
        if (recovered == null)
        {
            WriteLine("The installed course's layouts could not all be read back; choose Use the document's layouts. Nothing was changed.");
            return false;
        }
        foreach (var line in recovered.Report) WriteLine("layout read back: " + line);
        var plans = recovered.Plan.Layouts.Count > 0 ? recovered.Plan.Layouts : new List<HolePlan> { recovered.Plan };
        var blocked = new List<string>();
        foreach (var plan in plans)
        {
            var notes = new List<string>();
            plan.RemapOnto(document, notes);
            foreach (var line in notes)
            {
                WriteLine($"layout {plan.LayoutId} re-applied: " + line);
                if (line.Contains("must be stopped") || line.Contains("cannot be played")) blocked.Add(line);
            }
        }
        if (blocked.Count > 0)
        {
            WriteLine("The new document cannot supply every installed layout; choose Use the document's layouts. Nothing was changed.");
            return false;
        }
        _draft.LayoutPlans.Clear();
        foreach (var plan in plans) _draft.LayoutPlans[plan.LayoutId] = plan;
        _draft.EditedLayoutId = recovered.Plan.LayoutId.Length > 0 ? recovered.Plan.LayoutId : plans[0].LayoutId;
        return true;
    }

    /// <summary>The Update question: which layouts to play, and whether to keep the id.</summary>
    UpdateChoice? AskUpdate(string courseId)
    {
        var form = new Form
        {
            Text = "Update " + courseId,
            ClientSize = new Size(560, 210),
            StartPosition = FormStartPosition.CenterParent,
        };
        var intro = new Label
        {
            Text = $"'{courseId}' is already installed in {_state.DataFolder}.",
            AutoSize = true, Location = new Point(12, 10), MaximumSize = new Size(540, 0),
        };
        form.Controls.Add(intro);
        var keep = new RadioButton { Text = "Keep your current layouts", AutoSize = true, Location = new Point(12, 44), Checked = true };
        var useDoc = new RadioButton { Text = "Use the document's layouts", AutoSize = true, Location = new Point(12, 68) };
        var sameId = new RadioButton { Text = "Keep the same id", AutoSize = true, Location = new Point(12, 98), Checked = true };
        var newId = new RadioButton { Text = "Install as a new id", AutoSize = true, Location = new Point(12, 122) };
        var idBox = new TextBox { Location = new Point(160, 120), Width = 200 };
        var backup = new Label { Text = "The files this replaces are copied to a backup folder first, whatever you choose.", AutoSize = true, Location = new Point(12, 148) };
        var ok = new Button { Text = "Update", DialogResult = DialogResult.OK, Location = new Point(360, 172) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(450, 172) };
        form.Controls.Add(keep);
        form.Controls.Add(useDoc);
        form.Controls.Add(sameId);
        form.Controls.Add(newId);
        form.Controls.Add(idBox);
        form.Controls.Add(backup);
        form.Controls.Add(ok);
        form.Controls.Add(cancel);
        if (form.ShowDialog(this) != DialogResult.OK) return null;
        return new UpdateChoice
        {
            KeepLayouts = keep.Checked,
            NewId = newId.Checked ? idBox.Text.Trim() : "",
        };
    }

    /// <summary>The answer to the Update question.</summary>
    sealed class UpdateChoice
    {
        public bool KeepLayouts;
        public string NewId = "";
    }


    void BuildMap()
    {
        var document = _document;
        if (document == null || !document.IsStudioDocument)
        {
            WriteLine("Choose a GlideLine course file first.");
            return;
        }
        var courseId = _draft.DefaultCourseId();
        var exists = File.Exists(Path.Combine(_state.DataFolder, courseId + ".json"));
        if (exists)
        {
            var choice = AskUpdate(courseId);
            if (choice == null)
            {
                WriteLine("Nothing was changed.");
                return;
            }
            if (choice.NewId.Length > 0)
            {
                if (File.Exists(Path.Combine(_state.DataFolder, choice.NewId + ".json")))
                {
                    WriteLine($"'{choice.NewId}' is already installed; choose another id or cancel the update.");
                    return;
                }
                _courseId.Text = choice.NewId;
            }
            if (choice.KeepLayouts && !RecoverInstalledLayouts(courseId, document)) return;
            if (!choice.KeepLayouts) PlanFromDocument(document);
        }
        DraftFromWindow();
        foreach (var plan in _draft.OrderedPlans(document))
        {
            var problems = plan.ValidateAgainst(document);
            if (problems.Count > 0)
            {
                foreach (var line in problems) WriteLine($"Layout '{plan.LayoutId}' is not playable: " + line);
                return;
            }
        }
        if (!_ConfirmLong(document)) return;
        Run("building the scene (asset vendor, tree export, Unity build)", () =>
        {
            var entry = _runner.BuildMap(_draft);
            ReloadLibrary();
            WriteLine(entry.Problem.Length > 0 ? entry.Problem : $"{entry.Id} validates.");
        });
    }

    bool _ConfirmLong(StudioDocument document)
    {
        var courseId = _draft.DefaultCourseId();
        var exists = File.Exists(Path.Combine(_state.DataFolder, courseId + ".json"));
        var text = $"Build '{courseId}' from '{document.Name}'?\n"
            + $"Studio checkout: {(string.IsNullOrEmpty(_state.StudioRoot) ? "not found - the asset stage needs one" : _state.StudioRoot)}\n"
            + $"Unity editor: {(_state.UnityExe)}\n"
            + $"Unity project: {(_state.UnityProject)}\n"
            + $"This takes minutes and writes {_state.MapsFolder}\\{courseId}-map\\scene.bundle."
            + (exists ? "\nAn installed course with this id will be replaced (its files are backed up first)." : "");
        return MessageBox.Show(this, text, "Build the scene in Unity", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK;
    }

    void DraftFromWindow()
    {
        _draft.DocumentPath = _documentPath.Text;
        _draft.CourseId = _courseId.Text;
        _draft.CourseName = _courseName.Text;
        _draft.BaseCourse = ( _baseCourse.SelectedItem as BaseCourse)?.Id ?? "";
        _draft.WaterDrop = double.TryParse(_waterDrop.Text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var drop) && drop >= 0 && drop <= 20 ? drop : 5;
        // Every layout the window holds is converted, into one course file, which is how a document
        // with 9 layouts x 2 pins becomes one 18-hole course whose holes play different layouts.
        _draft.ConvertAllLayouts = _draft.LayoutPlans.Count > 1;
        _draft.MergeIntoOneCourse = true;
        _draft.OneLayoutPerGameHole = false;
        _draft.AssetPermissionReference = _permission.Text;
        _draft.PlanLayoutId = _draft.EditedLayoutId;
    }

    void RefreshImportControls()
    {
        var hasDocument = _document?.IsStudioDocument == true;
        var hasBase = _baseCourse.SelectedItem is BaseCourse;
        var canBuild = hasDocument && BuildNeedsReady();

        _baseHint.Text = _catalogCourses.Count switch
        {
            0 => "This needs the catalog the game writes. Open Disc Golf Masters and pick a course in its selector, then press Refresh.",
            _ => $"Base courses read from the catalog the game wrote ({_catalogCourses.Count} courses).",
        };
        _baseRecommend.Text = RecommendBaseLine();
        var recommended = RecommendBase();
        // The recommendation is offered, never forced over a choice the person made: a chosen base course
        // leaves the tag behind, and nothing here replaces it.
        if (recommended != null && _baseCourse.Tag as string != "chosen" && !Equals(_baseCourse.SelectedItem, recommended))
            _baseCourse.SelectedItem = recommended;

        foreach (var row in _prereqs)
        {
            var answer = PrereqState(row.Key);
            row.State.Text = answer.Found ? "in place" : answer.State;
            row.State.ForeColor = answer.Found ? Color.DarkGreen : Color.Firebrick;
            row.Path.Text = answer.Found ? "found in " + answer.Located : answer.Detail;
        }

        _needPanel.Visible = _radioStudio.Checked;
        // The radios may be switched off until a document is chosen, but their opening choice is already
        // made, and a switch here would undo it: keep the checked one, not the other.
        _playBuild.Enabled = hasDocument && canBuild;
        _playOnBase.Enabled = hasDocument;
        if (hasDocument && !canBuild && _playBuild.Checked) _playOnBase.Checked = true;
        _installButton.Text = hasDocument && File.Exists(Path.Combine(_state.DataFolder, _draft.DefaultCourseId() + ".json"))
            ? "Update\u2026" : "Install";
        _installButton.Enabled = hasDocument && hasBase;
        _preview.Enabled = hasDocument;
    }

    /// <summary>What the scene build needs, answered from what this machine has: the editor, a project, node, a checkout with its own node_modules.</summary>
    bool BuildNeedsReady()
        => _state.UnityExe.Length > 0 && _state.UnityProject.Length > 0 && _state.NodeExe.Length > 0 && StudioModulesReady();

    bool StudioModulesReady()
        => _state.StudioRoot.Length > 0 && Directory.Exists(Path.Combine(_state.StudioRoot, "node_modules"));

    /// <summary>The opening choice is applied once the page exists, because a radio's change runs the refresh.</summary>
    internal void ApplyOpeningPlayChoice()
    {
        _playBuild.Checked = _playBuild.Tag is bool b && b;
        if (!_playBuild.Checked) _playOnBase.Checked = true;
    }

    /// <summary>
    /// Whether the built-map path can run on this machine. It reads the same five answers the Import page
    /// shows, so the choice the page opens on is a choice the machine can carry out.
    /// </summary>
    internal bool MapBuildReady()
        => PrereqState("unity").Found && PrereqState("unityProject").Found && PrereqState("node").Found
            && PrereqState("studio").Found && PrereqState("studioModules").Found;

    /// <summary>Which of the two play modes the page is on, for the self test.</summary>
    internal bool MapBuildChosen => _playBuild?.Checked ?? false;

    /// <summary>
    /// What the Unity project block answers when its link is pressed: the folder the build wants, what it
    /// holds, where the one in this library's maps came from, and what happens with none of it.
    /// </summary>
    internal const string UnityProjectGuide =
        "The map build runs inside a Unity project - a folder holding Assets and ProjectSettings\\ProjectVersion.txt. "
        + "The build writes the document's data into Assets\\Data, runs the scene builder in Assets\\Editor, and takes "
        + "the finished bundle from build\\scene."
        + "\nA source checkout keeps a scratch project at _sandbox\\thunder-unity, and that is the project the built "
        + "maps in a library like this one were built in. Nothing here installs Unity or a project for you."
        + "\nPoint to it… names a project, Folders… does the same, and settings.json keeps the choice. With no project "
        + "the build cannot run, so the page opens on Play on a game course: the document's holes, tees and pins on a "
        + "shipped course, with no scene built.";

    /// <summary>
    /// One prerequisite as the Import page says it: what the check found, where it looked, and what to do
    /// when nothing was found. Every answer comes from LibraryState, which is what the build itself runs on,
    /// so a block that reads "in place" is the same answer the build would get.
    /// </summary>
    internal (string State, string Located, string Detail, bool Found) PrereqState(string key) => key switch
    {
        "unity" => _state.UnityExe.Length > 0
            ? ("in place", _state.UnityExe, "", true)
            : ("missing", "", "No Unity.exe under C:\\UnityEditors or C:\\Program Files\\Unity\\Hub\\Editor, and none named in Folders. Install it with Unity Hub, or press Point to it…", false),
        "unityProject" => _state.UnityProject.Length > 0
            ? ("in place", _state.UnityProject + (_state.UnityVersion.Length > 0 ? $" - it names Unity {_state.UnityVersion}" : ""), "", true)
            : ("missing", "", "No project with an Assets folder in the folders this window searches, and none named in Folders. "
                + "Point to the build project with Point to it…, or press What the build project is. "
                + "Play on a game course needs no Unity at all", false),
        "node" => _state.NodeExe.Length > 0
            ? ("in place", _state.NodeExe, "", true)
            : ("missing", "", "No node.exe in the Course Editor's own runtime folder and none on PATH. Install Node.js, then press Refresh.", false),
        "studio" => _state.StudioRoot.Length > 0
            ? ("in place", _state.StudioRoot + (_state.StudioVersion.Length > 0 ? $" - GlideLine {_state.StudioVersion}" : ""), "", true)
            : ("missing", "", "No GlideLine folder beside the library folders, and none named in Folders. Clone the repository, or point to your checkout with Point to it…", false),
        "studioModules" => _state.StudioRoot.Length == 0
            ? ("nothing to check yet", "", "There is no checkout to check until the GlideLine line above is found.", false)
            : StudioModulesReady()
                ? ("in place", Path.Combine(_state.StudioRoot, "node_modules"), "", true)
                : ("missing", "", $"Run npm install in {_state.StudioRoot}, then press Refresh - the tree export imports from that folder.", false),
        _ => ("", "", "", false),
    };

    /// <summary>
    /// Name a build need yourself when the search misses. The folder goes into settings.json and RefreshState
    /// re-reads it, so a path that is not really there is never used as if it were.
    /// </summary>
    void PickPrereq(string key)
    {
        string title = key switch
        {
            "unity" => "the Unity editor",
            "unityProject" => "the Unity project",
            "studio" => "the GlideLine checkout",
            _ => "",
        };
        if (title.Length == 0) return;
        var current = key switch
        {
            "unity" => _state.Settings.UnityEditorPath,
            "unityProject" => _state.Settings.UnityProject,
            "studio" => _state.Settings.StudioRoot,
            _ => "",
        };
        using var picker = new FolderBrowserDialog { Description = $"Choose {title}'s folder", SelectedPath = current };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        var chosen = picker.SelectedPath;
        if (key == "unity" && !File.Exists(chosen))
        {
            var exe = Path.Combine(chosen, "Editor", "Unity.exe");
            if (File.Exists(exe)) chosen = exe;
        }
        Run($"remembering {title}", () =>
        {
            switch (key)
            {
                case "unity": _state.Settings.UnityEditorPath = chosen; break;
                case "unityProject": _state.Settings.UnityProject = chosen; break;
                case "studio": _state.Settings.StudioRoot = chosen; break;
            }
            _state.Settings.Save(_appDirectory);
            RefreshState();
            RefreshImportControls();
            var answer = PrereqState(key);
            WriteLine(answer.Found
                ? $"{title}: {answer.Located}"
                : $"{title}: still not found - {answer.Detail}");
        });
    }

    /// <summary>
    /// The base course the game would put this document's holes on: a built-in layout with the same hole
    /// count whose per-hole distances sit closest to the document's, which is the rule the converter uses.
    /// The base decides which ground each hole plays on and where that course's hazards fall, so it is said
    /// out loud instead of left inside a dropdown nobody reads.
    /// </summary>
    BaseCourse? RecommendBase()
    {
        if (_catalogCourses.Count == 0) return null;
        var document = _document;
        if (document is null || document.Holes.Count == 0)
            return _catalogCourses.FirstOrDefault(course => course.Id == "MinokaSprings") ?? _catalogCourses.FirstOrDefault();
        BaseCourse? best = null;
        var bestScore = double.MaxValue;
        foreach (var course in _catalogCourses)
        {
            foreach (var layout in course.Layouts)
            {
                var score = LayoutDistanceScore(layout, document);
                if (score is null) continue;
                if (score.Value < bestScore) { bestScore = score.Value; best = course; }
            }
        }
        return best ?? _catalogCourses.FirstOrDefault();
    }

    /// <summary>A layout's distance from the document, or null when it is a different hole count.</summary>
    static double? LayoutDistanceScore(BaseCourseLayout layout, StudioDocument document)
    {
        if (layout.HoleLengthsMeters.Count != document.Holes.Count) return null;
        double score = 0;
        for (int index = 0; index < document.Holes.Count; index++)
            score += Math.Abs(layout.HoleLengthsMeters[index] - document.Holes[index].DistanceFeet * 0.3048);
        return score;
    }

    /// <summary>The recommendation in one line, with the layout it settled on.</summary>
    internal string RecommendBaseLine()
    {
        if (_catalogCourses.Count == 0) return "Recommended base course: none yet - the game has not written its catalog.";
        var recommended = RecommendBase();
        if (recommended is null) return "Recommended base course: none.";
        var document = _document;
        if (document is null || document.Holes.Count == 0)
            return $"Recommended base course: {recommended.Display} - pick one with the same hole count as your course, because each hole plays on the base course's ground.";
        var match = recommended.Layouts
            .Select(layout => (Layout: layout, Score: LayoutDistanceScore(layout, document)))
            .Where(candidate => candidate.Score is not null)
            .OrderBy(candidate => candidate.Score!.Value)
            .FirstOrDefault().Layout;
        return match is null
            ? $"Recommended base course: {recommended.Display} - no catalog layout has {document.Holes.Count} holes, so the closest course is offered."
            : $"Recommended base course: {recommended.Display}, layout '{match.Name}' - its {document.Holes.Count} holes sit closest to this document, and each hole plays on that layout's ground.";
    }

    void ShowImportPage()
    {
        _studioPanel.Visible = _radioStudio.Checked;
        _palletPanel.Visible = _radioPallet.Checked;
    }

    /// <summary>
    /// The folders this window works on, for the case a record beside the app does not answer. Only the
    /// answers the header shows are set here; settings.json holds them and RefreshState re-reads them, so
    /// a typed path that is not there is never used as if it were.
    /// </summary>
    void ChooseFolders()
    {
        var rows = new (string Label, string Value, string Tip)[]
        {
            ("Course library", _state.Settings.ContentFolder,
                "Where Data/ and Maps/ live. Left empty, the plugin's course-library.txt answers, else the plugin folder itself."),
            ("Plugin folder", _state.Settings.PluginFolderOverride,
                "The CustomCourseLoader folder the game loads. Left empty, loader-root.txt, the loader's doorstop config and the game folder answer."),
            ("Unity project", _state.Settings.UnityProject,
                "The scene-builder project. Needed for Build the GlideLine map."),
            ("Unity editor", _state.Settings.UnityEditorPath,
                "Editor\\Unity.exe. Needed for Build the GlideLine map."),
            ("GlideLine checkout", _state.Settings.StudioRoot,
                "A checkout of the Studio repo, with npm install run in it."),
        };

        var dialog = new Form
        {
            Text = "Folders this window works on",
            ClientSize = new Size(640, rows.Length * 40 + 52),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
        };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = rows.Length + 1 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
        dialog.Controls.Add(grid);

        var boxes = new List<TextBox>();
        for (int index = 0; index < rows.Length; index++)
        {
            var (label, value, tip) = rows[index];
            grid.Controls.Add(new Label { Text = label, AutoSize = true }, 0, index);
            var box = new TextBox { Text = value, Dock = DockStyle.Fill };
            Tip(box, tip);
            boxes.Add(box);
            grid.Controls.Add(box, 1, index);
            var browse = new Button { Text = "Browse\u2026", Dock = DockStyle.Fill };
            browse.Click += (_, _) =>
            {
                using var picker = new FolderBrowserDialog { Description = label, SelectedPath = value };
                if (picker.ShowDialog(dialog) == DialogResult.OK) box.Text = picker.SelectedPath;
            };
            grid.Controls.Add(browse, 2, index);
        }

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0) };
        var clear = new Button { Text = "Clear the choices", Size = new Size(150, 26) };
        clear.Click += (_, _) => { foreach (var box in boxes) box.Text = ""; };
        buttons.Controls.Add(clear);
        var save = new Button { Text = "Save", Size = new Size(90, 26) };
        save.Click += (_, _) =>
        {
            var saved = _state.Settings;
            saved.ContentFolder = boxes[0].Text.Trim();
            saved.PluginFolderOverride = boxes[1].Text.Trim();
            saved.UnityProject = boxes[2].Text.Trim();
            saved.UnityEditorPath = boxes[3].Text.Trim();
            saved.StudioRoot = boxes[4].Text.Trim();
            try
            {
                saved.Save(_appDirectory);
            }
            catch (Exception error)
            {
                WriteLine("could not write settings.json beside the exe: " + error.Message);
                return;
            }
            dialog.Close();
            RefreshState();
            for (int index = 0; index < boxes.Count; index++)
            {
                var typed = boxes[index].Text;
                if (typed.Length == 0) continue;
                var found = index switch
                {
                    0 => _state.ContentRoot,
                    1 => _state.PluginFolder,
                    2 => _state.UnityProject,
                    3 => _state.UnityExe,
                    _ => _state.StudioRoot,
                };
                if (!string.Equals(found, Path.GetFullPath(typed), StringComparison.OrdinalIgnoreCase))
                    WriteLine($"'{rows[index].Label}' did not resolve as a folder this window can use; the header shows what it uses instead.");
            }
        };
        buttons.Controls.Add(save);
        grid.Controls.Add(buttons, 0, rows.Length);
        // Enter saves, the way a person expects from a folder panel; Escape is left alone so a stray
        // key does not look like it saved.
        dialog.AcceptButton = save;
        dialog.ShowDialog();
    }

    void ChoosePallet()
    {
        var dialog = new OpenFileDialog { Filter = "Pallet archive (*.zip)|*.zip|All files (*.*)|*.*", Title = "Choose a BONELAB pallet ZIP (or extract it and choose a file inside)" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        LoadPallet(dialog.FileName);
    }

    void LoadPallet(string path)
    {
        var source = PalletSource.Read(path, _palletPage.Text.Trim());
        _palletSource = source;
        _palletPath.Text = path;
        foreach (var problem in source.Problems) WriteLine(problem);
        _palletLine.Text = source.Pallets.Count > 0 ? source.SummaryLine : "No pallet catalog found in this file.";
        _palletCatalog.Rows.Clear();
        foreach (var pallet in source.Pallets) _palletCatalog.Rows.Add(pallet.Name, pallet.Version, pallet.CatalogPath);
        _scenePick.Items.Clear();
        if (source.Pallets.Count == 0) return;

        // Only a scene the catalog pairs with a Unity bundle can be installed; the others are named in
        // the log rather than offered as a choice that would fail.
        foreach (var scene in source.Scenes(source.Pallets[0]))
        {
            if (scene.HasUnityScene) _scenePick.Items.Add(scene);
            else WriteLine($"{scene.Name}: no scene bundle in this pallet, so it is not offered.");
        }
        if (_scenePick.Items.Count > 0) _scenePick.SelectedIndex = 0;
        else WriteLine("This pallet carries no scene with a Unity bundle, so nothing can be added from it.");
    }

    void ImportPallet()
    {
        var source = _palletSource;
        var scene = _scenePick.SelectedItem as PalletSource.SceneRow;
        if (source == null || scene == null)
        {
            WriteLine("Choose a pallet and a scene first.");
            return;
        }
        var pallet = source.Pallets.FirstOrDefault() ?? throw new InvalidOperationException("No pallet in this archive.");
        var courseId = _palletId.Text.Length > 0 ? _palletId.Text : scene.Slug;
        if (File.Exists(Path.Combine(_state.DataFolder, courseId + ".json")) &&
            !Confirm($"'{courseId}' is already installed.\nReplace it with this scene?", "Replace this course?"))
        {
            WriteLine("Nothing was changed.");
            return;
        }
        Run("adding the scene", () =>
        {
            var entry = _runner.ImportPallet(source, pallet, scene, courseId,
                _palletName.Text.Length > 0 ? _palletName.Text : scene.Name,
                _palletBase.SelectedItem?.ToString() ?? "CanonPark", (int)_palletHoles.Value);
            ReloadLibrary();
            WriteLine(entry.Problem.Length > 0 ? entry.Problem : $"{entry.Id} validates.");
        });
    }
}

/// <summary>The answer to the export question: the permission source and the author to credit.</summary>
sealed class ExportAnswer
{
    public ExportAnswer(string permission, string author)
    {
        Permission = permission;
        Author = author;
    }

    public string Permission;
    public string Author;
}

/// <summary>A short question that is not a warning dialog: where the assets may be shared, and the author.</summary>
static class ExportPrompt
{
    public static ExportAnswer Ask(IWin32Window owner, string text)
    {
        var form = new Form { Text = "Asset permission", ClientSize = new Size(520, 156), StartPosition = FormStartPosition.CenterParent };
        form.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(500, 0), Location = new Point(12, 10) });
        form.Controls.Add(new Label { Text = "Permission source (required):", AutoSize = true, Location = new Point(12, 62) });
        var input = new TextBox { Location = new Point(12, 78), Width = 480 };
        form.Controls.Add(input);
        form.Controls.Add(new Label { Text = "Author to credit (optional):", AutoSize = true, Location = new Point(12, 100) });
        var author = new TextBox { Location = new Point(12, 116), Width = 480 };
        form.Controls.Add(author);
        var ok = new Button { Text = "Name them", DialogResult = DialogResult.OK, Location = new Point(360, 136) };
        var answer = form.ShowDialog(owner);
        return answer == DialogResult.OK ? new ExportAnswer(input.Text, author.Text) : new ExportAnswer("", "");
    }
}
