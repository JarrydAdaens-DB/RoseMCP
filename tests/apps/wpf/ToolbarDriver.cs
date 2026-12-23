using System.Runtime.CompilerServices;
using System.Windows.Automation;

namespace Rose.ProbeApp.Wpf;

/// <summary>
/// With <c>--drive-toolbar</c>, works the RoseMCP toolbar in this app through UI Automation, one command a line
/// on standard input, so a test can press a chip the way a screen reader does -- with no pointer, and on a
/// desktop that takes no input. UI Automation is a client of the app's own UI thread, so it runs here on a thread
/// of its own; on the UI thread it would wait on itself.
/// <list type="bullet">
/// <item><c>invoke &lt;name&gt;</c> presses the button of the tap's windows whose automation name is
/// <c>&lt;name&gt;</c>, or starts with it when it ends in <c>*</c>, and answers <c>invoked &lt;name&gt;</c>,
/// <c>disabled &lt;name&gt;</c> or <c>missing &lt;name&gt;</c>.</item>
/// <item><c>name &lt;name&gt;</c> answers <c>name &lt;full name&gt;</c> for the first such button, or
/// <c>missing</c>.</item>
/// <item><c>enabled &lt;name&gt;</c> answers <c>enabled true</c>, <c>enabled false</c> or <c>missing</c>.</item>
/// <item><c>block &lt;seconds&gt;</c> stops the app's UI thread for that long, as a long synchronous load does, and
/// answers <c>blocking</c> at once.</item>
/// <item><c>dialog open</c> opens a modal dialog and answers <c>opening</c>; the dialog then writes where its button is.</item>
/// </list>
/// Every answer is one line on standard output.
/// </summary>
internal static class ToolbarDriver
{
	[ModuleInitializer]
	internal static void StartIfAsked()
	{
		if (!Environment.GetCommandLineArgs().Contains("--drive-toolbar")) return;

		var thread = new Thread(Run) { IsBackground = true, Name = "toolbar driver" };
		thread.SetApartmentState(ApartmentState.MTA);
		thread.Start();
	}

	private static void Run()
	{
		while (Console.In.ReadLine() is { } line)
		{
			string answer;
			try
			{
				answer = Answer(line.Trim());
			}
			catch (Exception exception)
			{
				answer = $"failed {exception.GetType().Name}: {exception.Message}";
			}

			Console.Out.WriteLine(answer);
			Console.Out.Flush();
		}
	}

	private static string Answer(string line)
	{
		var space = line.IndexOf(' ');
		if (space < 0) return $"unknown {line}";

		var verb = line[..space];
		var name = line[(space + 1)..];

		if (verb == "block")
		{
			System.Windows.Application.Current.Dispatcher.BeginInvoke(() => Thread.Sleep(TimeSpan.FromSeconds(int.Parse(name))));
			return "blocking";
		}

		if (verb == "dialog")
		{
			System.Windows.Application.Current.Dispatcher.BeginInvoke(() => ((MainWindow)System.Windows.Application.Current.MainWindow).ShowDialogWithButton());
			return "opening";
		}

		var button = Find(name);

		switch (verb)
		{
			case "invoke":
				if (button is null) return $"missing {name}";
				if (!button.Current.IsEnabled) return $"disabled {name}";

				((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
				return $"invoked {name}";

			case "name":
				return button is null ? "missing" : $"name {button.Current.Name}";

			case "enabled":
				return button is null ? "missing" : $"enabled {(button.Current.IsEnabled ? "true" : "false")}";

			default:
				return $"unknown {line}";
		}
	}

	/// <summary>The first button named <paramref name="name"/> in a window of this process the tap put up: the toolbar, or the Delay chip's menu while it is open.</summary>
	private static AutomationElement? Find(string name)
	{
		var prefix = name.EndsWith('*');
		var wanted = prefix ? name[..^1] : name;

		// The tap's windows are owned by the app's, so UI Automation lists them under it, as panes named for their titles.
		var mine = new PropertyCondition(AutomationElement.ProcessIdProperty, Environment.ProcessId);
		var panes = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Pane);
		var buttons = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
		foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, mine))
		{
			foreach (AutomationElement pane in window.FindAll(TreeScope.Descendants, panes))
			{
				if (!pane.Current.Name.StartsWith("RoseMCP ", StringComparison.Ordinal)) continue;

				foreach (AutomationElement button in pane.FindAll(TreeScope.Descendants, buttons))
				{
					var label = button.Current.Name;
					var matches = prefix ? label.StartsWith(wanted, StringComparison.Ordinal) : label == wanted;
					if (matches) return button;
				}
			}
		}

		return null;
	}
}
