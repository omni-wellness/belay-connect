using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Threading;
using Forms = System.Windows.Forms;
using Wpf = System.Windows;
using Controls = System.Windows.Controls;

// A made-up stock form. It is no clinic's program and imitates none: it is here for the controls Windows programs are built of. It writes down what it was really made to do, which is what a claim about
// it is judged by. It takes in a field when the field is left, asks questions in windows of their own, and is slow at times.
//   BelayConnect.Practice forms|wpf <log>        then on standard input: rename, replace, tick, twin, hang, quit
internal sealed class Record : INotifyPropertyChanged
{
    public static string Log;
    private string _quantity = "70", _comment = "";
    public event PropertyChangedEventHandler PropertyChanged;
    public string Quantity { get { return _quantity; } set { _quantity = value; Changed("Quantity"); } }
    public string Comment { get { return _comment; } set { _comment = value; Changed("Comment"); } }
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
    public const string Title = "Item 1042 - Practice Stock";

    [STAThread]
    private static void Main(string[] args)
    {
        Record.Log = args[1];
        IPractice practice;
        if (args[0] == "forms")
        {
            Forms.Application.EnableVisualStyles();
            var form = new FormsStock();
            practice = form;
            form.Shown += delegate { Listen(practice); };
            Forms.Application.Run(form);
        }
        else
        {
            var window = new WpfStock();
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

internal sealed class FormsStock : Forms.Form, IPractice
{
    private readonly Record _record = new Record();
    private readonly Forms.TextBox _status, _slow, _length;
    private readonly Forms.CheckBox _fragile;
    private readonly Forms.ListBox _labels;
    private Forms.Button _save;

    public FormsStock()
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
        Shown("Item number", "1042");
        Add(new Forms.TextBox(), "Quantity").DataBindings.Add("Text", _record, "Quantity");
        Add(new Forms.TextBox(), "Comment").DataBindings.Add("Text", _record, "Comment");
        _length = Add(new Forms.TextBox { Text = "80" }, "Length");
        _length.Validating += delegate (object sender, CancelEventArgs e)
        {
            if (double.TryParse(_length.Text, out _)) return;
            e.Cancel = true;
            Forms.MessageBox.Show(this, "Length must be a number.", "Practice Stock");
        };
        _save = Add(new Forms.Button { Text = "Save item" }, "Save item", 30);
        _save.Click += Save;
        _status = Shown("Item status", "Draft");
        var slow = Add(new Forms.Button { Text = "Send letter" }, "Send letter", 30);
        _slow = Shown("Letter status", "Not sent");
        slow.Click += delegate { Record.Write("letter sent"); Thread.Sleep(3000); _slow.Text = "Sent"; };
        _fragile = Add(new Forms.CheckBox { Text = "Fragile" }, "Fragile");
        _fragile.CheckedChanged += delegate { Record.Write("fragile " + _fragile.Checked); };
        var add = Add(new Forms.Button { Text = "Add label" }, "Add label", 30);
        _labels = Add(new Forms.ListBox(), "Labels", 70);
        add.Click += delegate
        {
            using (var ask = new Forms.Form { Text = "New label", StartPosition = Forms.FormStartPosition.CenterParent, ClientSize = new Size(360, 120) })
            {
                var what = new Forms.TextBox { AccessibleName = "Words", Left = 100, Top = 10, Width = 220 };
                var ok = new Forms.Button { Text = "Add it", AccessibleName = "Add it", Left = 100, Top = 50, Width = 100, DialogResult = Forms.DialogResult.OK };
                ask.Controls.Add(what);
                ask.Controls.Add(ok);
                if (ask.ShowDialog(this) != Forms.DialogResult.OK) return;
                Record.Write("label " + what.Text);
                _labels.Items.Add(what.Text);
            }
        };
        var tabs = Add(new Forms.TabControl(), "Sections", 60);
        tabs.TabPages.Add("Details");
        tabs.TabPages.Add("History");
        tabs.SelectedIndexChanged += delegate { Record.Write("tab " + tabs.SelectedTab.Text); };
        var size = Add(new Forms.ComboBox { DropDownStyle = Forms.ComboBoxStyle.DropDownList }, "Size");
        size.Items.AddRange(new object[] { "Small", "Medium", "Large" });
        size.SelectedIndex = 0;
        size.SelectedIndexChanged += delegate { Record.Write("size " + size.Text); };
        var priority = Add(new Forms.TrackBar { Maximum = 10 }, "Priority", 40);
        priority.ValueChanged += delegate { Record.Write("priority " + priority.Value); };
    }

    private void Save(object sender, EventArgs e)
    {
        Record.Write("saved quantity=" + _record.Quantity + " comment=" + _record.Comment + " length=" + _length.Text);
        _status.Text = "Saved";
    }

    public void Post(Action act) { BeginInvoke(act); }

    public void Do(string what)
    {
        if (what == "rename") { _save.Text = _save.AccessibleName = "Delete record"; }
        if (what == "replace")
        {
            var other = new Forms.Button { Text = "Save item", AccessibleName = "Save item", Bounds = _save.Bounds };
            other.Click += delegate { Record.Write("pressed the other one"); };
            Controls.Remove(_save);
            _save.Dispose();
            Controls.Add(_save = other);
        }
        if (what == "tick") _fragile.Checked = true;
        if (what == "twin") new FormsStock().Show();
        if (what == "hang") { Record.Write("hanging"); Thread.Sleep(25000); }
    }
}

internal sealed class WpfStock : Wpf.Window, IPractice
{
    private readonly Record _record = new Record();
    private readonly Controls.StackPanel _all = new Controls.StackPanel { Margin = new Wpf.Thickness(12) };
    private readonly Controls.TextBox _status, _length;
    private readonly Controls.CheckBox _fragile;
    private Controls.Button _save;

    private static T Named<T>(T control, string name) where T : Wpf.DependencyObject
    {
        Wpf.Automation.AutomationProperties.SetName(control, name);
        return control;
    }

    public WpfStock()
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
        Shown("Item number", "1042");
        Bound("Quantity");
        Bound("Comment");
        _length = Add(new Controls.TextBox { Text = "80" }, "Length");
        _length.LostKeyboardFocus += delegate
        {
            if (!double.TryParse(_length.Text, out _)) Wpf.MessageBox.Show(this, "Length must be a number.", "Practice Stock");
        };
        _save = Add(new Controls.Button { Content = "Save item" }, "Save item");
        _save.Click += Save;
        _status = Shown("Item status", "Draft");
        var slow = Add(new Controls.Button { Content = "Send letter" }, "Send letter");
        var sent = Shown("Letter status", "Not sent");
        slow.Click += delegate { Record.Write("letter sent"); Thread.Sleep(3000); sent.Text = "Sent"; };
        _fragile = Add(new Controls.CheckBox { Content = "Fragile" }, "Fragile");
        _fragile.Checked += delegate { Record.Write("fragile True"); };
        _fragile.Unchecked += delegate { Record.Write("fragile False"); };
        var add = Add(new Controls.Button { Content = "Add label" }, "Add label");
        var labels = Add(new Controls.ListBox { Height = 60 }, "Labels");
        add.Click += delegate
        {
            var what = Named(new Controls.TextBox { Width = 220 }, "Words");
            var ok = Named(new Controls.Button { Content = "Add it", Margin = new Wpf.Thickness(0, 10, 0, 0) }, "Add it");
            var rows = new Controls.StackPanel { Margin = new Wpf.Thickness(14) };
            rows.Children.Add(what);
            rows.Children.Add(ok);
            var ask = new Wpf.Window { Title = "New label", Owner = this, Width = 360, Height = 150, Content = rows, WindowStartupLocation = Wpf.WindowStartupLocation.CenterOwner };
            ok.Click += delegate { ask.DialogResult = true; };
            if (ask.ShowDialog() != true) return;
            Record.Write("label " + what.Text);
            labels.Items.Add(what.Text);
        };
        var tabs = Add(new Controls.TabControl { Height = 60 }, "Sections");
        tabs.Items.Add(new Controls.TabItem { Header = "Details" });
        tabs.Items.Add(new Controls.TabItem { Header = "History" });
        tabs.SelectionChanged += delegate { if (IsLoaded) Record.Write("tab " + ((Controls.TabItem)tabs.SelectedItem).Header); };
        var size = Add(new Controls.ComboBox(), "Size");
        foreach (var kind in new[] { "Small", "Medium", "Large" }) size.Items.Add(kind);
        size.SelectedIndex = 0;
        size.SelectionChanged += delegate { Record.Write("size " + size.SelectedItem); };
        var priority = Add(new Controls.Slider { Maximum = 10 }, "Priority");
        priority.ValueChanged += delegate { Record.Write("priority " + priority.Value); };
    }

    private void Save(object sender, Wpf.RoutedEventArgs e)
    {
        Record.Write("saved quantity=" + _record.Quantity + " comment=" + _record.Comment + " length=" + _length.Text);
        _status.Text = "Saved";
    }

    public void Post(Action act) { Dispatcher.BeginInvoke(act); }

    public void Do(string what)
    {
        if (what == "rename") { _save.Content = "Delete record"; Named(_save, "Delete record"); }
        if (what == "replace")
        {
            var other = Named(new Controls.Button { Content = "Save item", Margin = _save.Margin }, "Save item");
            other.Click += delegate { Record.Write("pressed the other one"); };
            var at = _all.Children.IndexOf(_save);
            _all.Children.RemoveAt(at);
            _all.Children.Insert(at, _save = other);
        }
        if (what == "tick") _fragile.IsChecked = true;
        if (what == "twin") new WpfStock().Show();
        if (what == "hang") { Record.Write("hanging"); Thread.Sleep(25000); }
    }
}
