using Conatus.Engine;
using Conatus.Engine.Parameters;
using Conatus.Standalone.Dialogs;

namespace Conatus.Standalone.Developer;

/// <summary>
/// One line of the developer panel: a lock box for the randomizer, the parameter's name, a
/// control that fits its kind - a slider for a continuous or a whole-number value, a check box
/// for a switch, a drop-down for a choice or a wheel target, a button for a trigger - and the
/// value as the panel words it. A double click on the value of a slider asks for one to be
/// typed, read the way it is shown ("20 ms", "-6 dB", "25 %").
///
/// <para>
/// The control writes the parameter bank as it is moved. A poll brings every control up to
/// what the bank holds - after a preset, a roll, a morph - under a guard, so showing a value
/// never writes it back. <see cref="SelfTest"/> works the control itself from one end to the
/// other and checks that the parameter followed: that is how a script shows that every
/// parameter can be changed from here.
/// </para>
/// </summary>
internal sealed class ParameterRow : UserControl
{
    public const int RowHeight = 26;
    public const int RowWidth = 470;

    private const int SliderSteps = 1000;
    private const float FollowTolerance = 1e-4f;

    private static readonly ToolTip Tips = new() { AutoPopDelay = 12000, InitialDelay = 400 };

    private readonly ConatusEngine engine;
    private readonly ParamInfo info;
    private readonly CheckBox lockBox;
    private readonly Label valueLabel;
    private readonly TrackBar? slider;
    private readonly CheckBox? toggle;
    private readonly ComboBox? choice;
    private readonly Button? fire;
    private bool updating;
    private bool pressed;
    private float shownValue = float.NaN;

    public ParameterRow(ConatusEngine engine, ParamInfo info)
    {
        this.engine = engine;
        this.info = info;
        Height = RowHeight;
        Width = RowWidth;
        Margin = new Padding(0);

        lockBox = new CheckBox { Left = 4, Top = 5, Width = 16, Height = 16 };
        lockBox.CheckedChanged += (_, _) =>
        {
            if (!updating)
                engine.Locks[info.Index] = lockBox.Checked;
        };
        Tips.SetToolTip(lockBox, "Lock: the randomizer leaves this parameter alone");

        var nameLabel = new Label { Left = 24, Top = 5, Width = 130, Height = 16, Text = info.Name, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        var range = info.Kind == ParamKind.Choice ? string.Join(" / ", info.Choices) : $"{info.Format(info.Min)} .. {info.Format(info.Max)}, default {info.Format(info.Default)}";
        Tips.SetToolTip(nameLabel, $"{info.Id} (#{info.Index}) · {info.Kind} · \"{info.ShortName}\"\n{range}");

        Control control;
        if (info.Unit == Units.Target)
        {
            choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            choice.Items.Add("None");
            foreach (var target in ParameterTable.All)
                choice.Items.Add(target.Name);

            choice.SelectedIndexChanged += OnChoiceChanged;
            control = choice;
        }
        else
        {
            switch (info.Kind)
            {
                case ParamKind.Toggle:
                    toggle = new CheckBox { Text = "On", Width = 60, Height = 20 };
                    toggle.CheckedChanged += (_, _) =>
                    {
                        if (!updating)
                            engine.Parameters.Set(info.Id, toggle.Checked);
                    };
                    control = toggle;
                    break;
                case ParamKind.Choice:
                    choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                    foreach (var name in info.Choices)
                        choice.Items.Add(name);

                    choice.SelectedIndexChanged += OnChoiceChanged;
                    control = choice;
                    break;
                case ParamKind.Trigger:
                    fire = new Button { Text = "Fire", Width = 80, Height = 22 };
                    fire.Click += (_, _) => engine.Parameters.Set(info.Id, 1f);
                    control = fire;
                    break;
                default:
                    slider = new TrackBar { TickStyle = TickStyle.None, AutoSize = false, Height = 24, SmallChange = 1 };
                    if (info.Kind == ParamKind.Integer)
                    {
                        slider.Minimum = (int)info.Min;
                        slider.Maximum = (int)info.Max;
                        slider.LargeChange = Math.Max(1, (int)((info.Max - info.Min) / 20));
                    }
                    else
                    {
                        slider.Minimum = 0;
                        slider.Maximum = SliderSteps;
                        slider.LargeChange = SliderSteps / 20;
                    }

                    slider.ValueChanged += (_, _) =>
                    {
                        if (!updating)
                            engine.Parameters.Set(info.Id, FromSlider(slider.Value));
                    };
                    slider.MouseDown += (_, _) => pressed = true;
                    slider.MouseUp += (_, _) => pressed = false;
                    slider.MouseCaptureChanged += (_, _) =>
                    {
                        if (!slider.Capture)
                            pressed = false;
                    };
                    control = slider;
                    break;
            }
        }

        control.Left = 158;
        control.Top = control is TrackBar ? 1 : 3;
        if (control is not CheckBox and not Button)
            control.Width = 220;

        valueLabel = new Label { Left = 382, Top = 5, Width = 84, Height = 16, TextAlign = ContentAlignment.MiddleRight };
        if (slider is not null)
        {
            valueLabel.Cursor = Cursors.Hand;
            valueLabel.DoubleClick += (_, _) => TypeValue();
            Tips.SetToolTip(valueLabel, "Double-click to type a value");
        }

        Controls.AddRange([lockBox, nameLabel, control, valueLabel]);
    }

    public ParamInfo Info => info;

    /// <summary>The UI timer: shows what the bank and the locks hold, and writes nothing back.</summary>
    public void Poll()
    {
        var value = engine.Parameters.Get(info.Id);
        updating = true;
        try
        {
            var locked = engine.Locks[info.Index];
            if (lockBox.Checked != locked)
                lockBox.Checked = locked;

            if (value == shownValue)
                return;

            // A slider that is being dragged is the one writing: only its readout follows.
            if (!pressed)
                Show(value);

            shownValue = value;
            valueLabel.Text = info.Format(value);
        }
        finally
        {
            updating = false;
        }
    }

    /// <summary>
    /// Moves the row's own control to each of its ends and reads the parameter back, then does
    /// the same with the lock. The parameter and the lock are left as they were.
    /// </summary>
    /// <returns>What did not follow, or null when everything did.</returns>
    public string? SelfTest()
    {
        var bank = engine.Parameters;
        var before = bank.Get(info.Id);
        var wasLocked = engine.Locks[info.Index];
        string? failure = null;
        if (slider is not null)
        {
            failure = Drive(slider, slider.Minimum, info.Min) ?? Drive(slider, slider.Maximum, info.Max);
        }
        else if (toggle is not null)
        {
            toggle.Checked = true;
            toggle.Checked = false;
            failure = Expect(0f);
            toggle.Checked = true;
            failure ??= Expect(1f);
        }
        else if (choice is not null)
        {
            var last = choice.Items.Count - 1;
            choice.SelectedIndex = last;
            choice.SelectedIndex = 0;
            failure = Expect(info.Min);
            choice.SelectedIndex = last;
            failure ??= Expect(info.Max);
        }
        else if (fire is not null)
        {
            bank.Set(info.Id, 0f);
            fire.PerformClick();
            failure = Expect(1f);
        }
        else
        {
            failure = "has no control";
        }

        lockBox.Checked = !wasLocked;
        if (engine.Locks[info.Index] == wasLocked)
            failure ??= "the lock box does not set the lock";

        lockBox.Checked = wasLocked;
        engine.Locks[info.Index] = wasLocked;
        bank.Set(info.Id, before);
        shownValue = float.NaN;

        return failure is null ? null : $"{info.Name}: {failure}";
    }

    private string? Drive(TrackBar bar, int position, float expected)
    {
        // Off the position first, so that going there is a change the control reports.
        if (bar.Value == position)
            bar.Value = position == bar.Minimum ? bar.Maximum : bar.Minimum;

        bar.Value = position;

        return Expect(expected);
    }

    private string? Expect(float expected)
    {
        var got = engine.Parameters.Get(info.Id);

        return MathF.Abs(got - expected) <= FollowTolerance * MathF.Max(1f, MathF.Abs(expected)) ? null : $"the control was set to {info.Format(expected)} and the parameter reads {info.Format(got)}";
    }

    private void Show(float value)
    {
        if (slider is not null)
            slider.Value = Math.Clamp(ToSlider(value), slider.Minimum, slider.Maximum);
        else if (toggle is not null)
            toggle.Checked = value >= 0.5f;
        else if (choice is not null)
            choice.SelectedIndex = Math.Clamp((int)MathF.Round(value), 0, choice.Items.Count - 1);
    }

    private int ToSlider(float value) => info.Kind == ParamKind.Integer ? (int)MathF.Round(value) : (int)MathF.Round(info.ToNormalized(value) * SliderSteps);

    private float FromSlider(int position) => info.Kind == ParamKind.Integer ? position : info.FromNormalized(position / (float)SliderSteps);

    private void OnChoiceChanged(object? sender, EventArgs e)
    {
        if (!updating && choice is not null && choice.SelectedIndex >= 0)
            engine.Parameters.Set(info.Id, choice.SelectedIndex);
    }

    private void TypeValue()
    {
        var current = engine.Parameters.Get(info.Id);
        var typed = InputDialog.Prompt(this, info.Name, $"{info.Format(info.Min)} .. {info.Format(info.Max)}", info.Format(current));
        if (typed is null)
            return;

        if (ParameterText.TryParse(info, typed, out var value))
            engine.Parameters.Set(info.Id, value);
        else
            MessageBox.Show(this, $"'{typed}' is not a value for {info.Name} (for example {info.Format(info.Default)}).", info.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
