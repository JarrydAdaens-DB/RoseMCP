using System.Windows;

namespace Rose.ProbeApp.Wpf;

/// <summary>
/// The window the live-edit safety tests change, opened by <c>--edit-window</c>. Its data counts every write made to
/// it, in <c>Writes</c>, which is how a test can tell an edit that changed the screen from one that changed the app.
/// </summary>
public partial class EditWindow : Window
{
	public EditWindow()
	{
		InitializeComponent();
		DataContext = new Data(this);
	}

	private sealed class Data(EditWindow window)
	{
		private bool _saved;
		private int _writes;

		public bool Saved
		{
			get => _saved;
			set
			{
				_saved = value;
				window.Writes.Text = "writes: " + ++_writes;
			}
		}
	}
}
