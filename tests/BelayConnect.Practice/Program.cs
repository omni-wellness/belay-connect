using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Threading;
using Forms = System.Windows.Forms;
using Wpf = System.Windows;
using Controls = System.Windows.Controls;

// A made-up record program with a made-up patient. It writes down what it was really made to do, which is what a claim about
// it is judged by. It takes in a field when the field is left, asks questions in windows of their own, and is slow at times.
//   BelayConnect.Practice forms|wpf <log>        then on standard input: rename, replace, tick, twin, hang, quit
internal sealed class Record : INotifyPropertyChanged
{
    public static string Log;
    private string _pulse = "70", _note = "";
    public event PropertyChangedEventHandler PropertyChanged;
    public string Pulse { get { return _pulse; } set { _pulse = value; Changed("Pulse"); } }
    public string Note { get { return _note; } set { _note = value; Changed("Note"); } }
    private void Changed(string name) { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(name)); }

    public static void Write(string line) { lock (typeof(Record)) File.AppendAllText(Log, line + "\n"); }
}

internal interface IPractice
{
    void Do(string what);
    void Post(Action act);
}

internal static class Program
{
    public const string Title = "Testa Synthetic - Practice Records";

    [STAThread]
    private static void Main(string[] args)
    {
        Record.Log = args[1];
        IPractice practice;
        if (args[0] == "forms")
        {
            Forms.Application.EnableVisualStyles();
            var form = new FormsRecords();
            practice = form;
            form.Shown += delegate { Listen(practice); };
            Forms.Application.Run(form);
        }
        else
        {
            var window = new WpfRecords();
            practice = window;
            window.ContentRendered += delegate { Listen(practice); };
            new Wpf.Application().Run(window);
        }
    }

    private static void Listen(IPractice practice)
    {
        Record.Write("ready");
        new Thread(delegate ()
        {
            string line;
            while ((line = Console.In.ReadLine()) != null)
            {
                var what = line.Trim();
                if (what == "quit") break;
                practice.Post(delegate { practice.Do(what); Record.Write("did " + what); });
            }
            Environment.Exit(0);
        }) { IsBackground = true }.Start();
    }
}

internal sealed class FormsRecords : Forms.Form, IPractice
{
    private readonly Record _record = new Record();
    private readonly Forms.TextBox _status, _slow, _weight;
    private readonly Forms.CheckBox _smoker;
    private readonly Forms.ListBox _allergies;
    private Forms.Button _save;

    public FormsRecords()
    {
        Text = Program.Title;
        StartPosition = Forms.FormStartPosition.Manual;
        Bounds = new Rectangle(160, 90, 760, 720);
        var y = 10;
        T Add<T>(T control, string name, int height = 26) where T : Forms.Control
        {
            control.AccessibleName = name;
            control.SetBounds(200, y, 320, height);
            y += height + 8;
            Controls.Add(control);
            return control;
        }
        Forms.TextBox Shown(string name, string value) { return Add(new Forms.TextBox { ReadOnly = true, Text = value }, name); }
        Shown("Date of birth", "01/02/1960");
        Add(new Forms.TextBox(), "Pulse").DataBindings.Add("Text", _record, "Pulse");
        Add(new Forms.TextBox(), "Note").DataBindings.Add("Text", _record, "Note");
        _weight = Add(new Forms.TextBox { Text = "80" }, "Weight");
        _weight.Validating += delegate (object sender, CancelEventArgs e)
        {
            if (double.TryParse(_weight.Text, out _)) return;
            e.Cancel = true;
            Forms.MessageBox.Show(this, "Weight must be a number.", "Practice Records");
        };
        _save = Add(new Forms.Button { Text = "Save vitals" }, "Save vitals", 30);
        _save.Click += Save;
        _status = Shown("Vitals status", "Draft");
        var slow = Add(new Forms.Button { Text = "Send letter" }, "Send letter", 30);
        _slow = Shown("Letter status", "Not sent");
        slow.Click += delegate { Record.Write("letter sent"); Thread.Sleep(3000); _slow.Text = "Sent"; };
        _smoker = Add(new Forms.CheckBox { Text = "Smoker" }, "Smoker");
        _smoker.CheckedChanged += delegate { Record.Write("smoker " + _smoker.Checked); };
        var add = Add(new Forms.Button { Text = "Add allergy" }, "Add allergy", 30);
        _allergies = Add(new Forms.ListBox(), "Allergies", 70);
        add.Click += delegate
        {
            using (var ask = new Forms.Form { Text = "New allergy", StartPosition = Forms.FormStartPosition.CenterParent, ClientSize = new Size(360, 120) })
            {
                var what = new Forms.TextBox { AccessibleName = "Substance", Left = 100, Top = 10, Width = 220 };
                var ok = new Forms.Button { Text = "Add it", AccessibleName = "Add it", Left = 100, Top = 50, Width = 100, DialogResult = Forms.DialogResult.OK };
                ask.Controls.Add(what);
                ask.Controls.Add(ok);
                if (ask.ShowDialog(this) != Forms.DialogResult.OK) return;
                Record.Write("allergy " + what.Text);
                _allergies.Items.Add(what.Text);
            }
        };
        var tabs = Add(new Forms.TabControl(), "Sections", 60);
        tabs.TabPages.Add("Chart");
        tabs.TabPages.Add("Billing");
        tabs.SelectedIndexChanged += delegate { Record.Write("tab " + tabs.SelectedTab.Text); };
        var visit = Add(new Forms.ComboBox { DropDownStyle = Forms.ComboBoxStyle.DropDownList }, "Visit type");
        visit.Items.AddRange(new object[] { "New patient", "Follow-up", "Procedure" });
        visit.SelectedIndex = 0;
        visit.SelectedIndexChanged += delegate { Record.Write("visit " + visit.Text); };
        var pain = Add(new Forms.TrackBar { Maximum = 10 }, "Pain score", 40);
        pain.ValueChanged += delegate { Record.Write("pain " + pain.Value); };
    }

    private void Save(object sender, EventArgs e)
    {
        Record.Write("saved pulse=" + _record.Pulse + " note=" + _record.Note + " weight=" + _weight.Text);
        _status.Text = "Saved";
    }

    public void Post(Action act) { BeginInvoke(act); }

    public void Do(string what)
    {
        if (what == "rename") { _save.Text = _save.AccessibleName = "Delete record"; }
        if (what == "replace")
        {
            var other = new Forms.Button { Text = "Save vitals", AccessibleName = "Save vitals", Bounds = _save.Bounds };
            other.Click += delegate { Record.Write("pressed the other one"); };
            Controls.Remove(_save);
            _save.Dispose();
            Controls.Add(_save = other);
        }
        if (what == "tick") _smoker.Checked = true;
        if (what == "twin") new FormsRecords().Show();
        if (what == "hang") { Record.Write("hanging"); Thread.Sleep(25000); }
    }
}

internal sealed class WpfRecords : Wpf.Window, IPractice
{
    private readonly Record _record = new Record();
    private readonly Controls.StackPanel _all = new Controls.StackPanel { Margin = new Wpf.Thickness(12) };
    private readonly Controls.TextBox _status, _weight;
    private readonly Controls.CheckBox _smoker;
    private Controls.Button _save;

    private static T Named<T>(T control, string name) where T : Wpf.DependencyObject
    {
        Wpf.Automation.AutomationProperties.SetName(control, name);
        return control;
    }

    public WpfRecords()
    {
        Title = Program.Title;
        WindowStartupLocation = Wpf.WindowStartupLocation.Manual;
        Left = 160; Top = 60; Width = 560; Height = 700;
        Content = _all;
        T Add<T>(T control, string name) where T : Wpf.FrameworkElement
        {
            control.Margin = new Wpf.Thickness(0, 3, 0, 3);
            _all.Children.Add(Named(control, name));
            return control;
        }
        Controls.TextBox Bound(string name)
        {
            var box = Add(new Controls.TextBox { DataContext = _record }, name);
            box.SetBinding(Controls.TextBox.TextProperty, new Wpf.Data.Binding(name));
            return box;
        }
        Controls.TextBox Shown(string name, string value) { return Add(new Controls.TextBox { IsReadOnly = true, Text = value }, name); }
        Shown("Date of birth", "01/02/1960");
        Bound("Pulse");
        Bound("Note");
        _weight = Add(new Controls.TextBox { Text = "80" }, "Weight");
        _weight.LostKeyboardFocus += delegate
        {
            if (!double.TryParse(_weight.Text, out _)) Wpf.MessageBox.Show(this, "Weight must be a number.", "Practice Records");
        };
        _save = Add(new Controls.Button { Content = "Save vitals" }, "Save vitals");
        _save.Click += Save;
        _status = Shown("Vitals status", "Draft");
        var slow = Add(new Controls.Button { Content = "Send letter" }, "Send letter");
        var sent = Shown("Letter status", "Not sent");
        slow.Click += delegate { Record.Write("letter sent"); Thread.Sleep(3000); sent.Text = "Sent"; };
        _smoker = Add(new Controls.CheckBox { Content = "Smoker" }, "Smoker");
        _smoker.Checked += delegate { Record.Write("smoker True"); };
        _smoker.Unchecked += delegate { Record.Write("smoker False"); };
        var add = Add(new Controls.Button { Content = "Add allergy" }, "Add allergy");
        var allergies = Add(new Controls.ListBox { Height = 60 }, "Allergies");
        add.Click += delegate
        {
            var what = Named(new Controls.TextBox { Width = 220 }, "Substance");
            var ok = Named(new Controls.Button { Content = "Add it", Margin = new Wpf.Thickness(0, 10, 0, 0) }, "Add it");
            var rows = new Controls.StackPanel { Margin = new Wpf.Thickness(14) };
            rows.Children.Add(what);
            rows.Children.Add(ok);
            var ask = new Wpf.Window { Title = "New allergy", Owner = this, Width = 360, Height = 150, Content = rows, WindowStartupLocation = Wpf.WindowStartupLocation.CenterOwner };
            ok.Click += delegate { ask.DialogResult = true; };
            if (ask.ShowDialog() != true) return;
            Record.Write("allergy " + what.Text);
            allergies.Items.Add(what.Text);
        };
        var tabs = Add(new Controls.TabControl { Height = 60 }, "Sections");
        tabs.Items.Add(new Controls.TabItem { Header = "Chart" });
        tabs.Items.Add(new Controls.TabItem { Header = "Billing" });
        tabs.SelectionChanged += delegate { if (IsLoaded) Record.Write("tab " + ((Controls.TabItem)tabs.SelectedItem).Header); };
        var visit = Add(new Controls.ComboBox(), "Visit type");
        foreach (var kind in new[] { "New patient", "Follow-up", "Procedure" }) visit.Items.Add(kind);
        visit.SelectedIndex = 0;
        visit.SelectionChanged += delegate { Record.Write("visit " + visit.SelectedItem); };
        var pain = Add(new Controls.Slider { Maximum = 10 }, "Pain score");
        pain.ValueChanged += delegate { Record.Write("pain " + pain.Value); };
    }

    private void Save(object sender, Wpf.RoutedEventArgs e)
    {
        Record.Write("saved pulse=" + _record.Pulse + " note=" + _record.Note + " weight=" + _weight.Text);
        _status.Text = "Saved";
    }

    public void Post(Action act) { Dispatcher.BeginInvoke(act); }

    public void Do(string what)
    {
        if (what == "rename") { _save.Content = "Delete record"; Named(_save, "Delete record"); }
        if (what == "replace")
        {
            var other = Named(new Controls.Button { Content = "Save vitals", Margin = _save.Margin }, "Save vitals");
            other.Click += delegate { Record.Write("pressed the other one"); };
            var at = _all.Children.IndexOf(_save);
            _all.Children.RemoveAt(at);
            _all.Children.Insert(at, _save = other);
        }
        if (what == "tick") _smoker.IsChecked = true;
        if (what == "twin") new WpfRecords().Show();
        if (what == "hang") { Record.Write("hanging"); Thread.Sleep(25000); }
    }
}
