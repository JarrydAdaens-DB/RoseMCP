namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>What the pointer does when it is over the app: nothing, picking, or measuring. One at a time.</summary>
internal enum PointerMode
{
	Idle,
	Select,
	Rulers,
}

/// <summary>What Magnify is showing: nothing, the app scaled in place, or the pixel lens.</summary>
internal enum ZoomKind
{
	Off,
	Transform,
	Lens,
}

/// <summary>
/// The state the toolbar is drawn from, shared by every tool: the facts the in-box tap's <c>Chrome()</c> reads
/// to decide which chip is lit and which is enabled, and that decide whether the panel is busy.
/// <para>
/// One for the life of this copy of the tap, and untouched by a session ending: the mode, the pick, Just my
/// XAML, the delay and the zoom belong to the person using the app, not to the host that came and went. UI
/// thread only, the overlay's; nothing here is locked.
/// </para>
/// <para>
/// Setting a property to a new value raises <see cref="Changed"/>, which the toolbar answers by drawing its
/// chips again, so a tool changes what it owns here and never paints a chip itself.
/// </para>
/// </summary>
internal sealed class OverlayState
{
	/// <summary>The one state, created on first use.</summary>
	public static OverlayState Current { get; } = new();

	/// <summary>Raised after any property here changes value.</summary>
	public event Action? Changed;

	/// <summary>The pointer mode, reported by name as <c>idle</c>, <c>select</c> or <c>rulers</c>.</summary>
	public PointerMode Mode
	{
		get;
		set => Set(ref field, value);
	}

	/// <summary>Seconds Select counts down before it arms: 0, 3, 5 or 10. Kept after a pick.</summary>
	public int DelaySeconds
	{
		get;
		set => Set(ref field, value);
	}

	/// <summary>Whether a pick prefers the element declared in the app's own markup. On until somebody turns it off.</summary>
	public bool JustMyXaml
	{
		get;
		set => Set(ref field, value);
	} = true;

	/// <summary>Whether agents' live edits are outlined over the app. On until somebody turns it off, and kept across sessions.</summary>
	public bool ChangesShown
	{
		get;
		set => Set(ref field, value);
	} = true;

	/// <summary>What Magnify is showing.</summary>
	public ZoomKind Zoom
	{
		get;
		set => Set(ref field, value);
	}

	/// <summary>Whether the Delay tool is busy: its menu open, or a countdown running.</summary>
	public bool TimerBusy
	{
		get;
		set => Set(ref field, value);
	}

	/// <summary>Whether something is picked.</summary>
	public bool HasPick
	{
		get;
		set => Set(ref field, value);
	}

	/// <summary>Whether an Ask press is waiting for the host to collect it.</summary>
	public bool AskWaiting
	{
		get;
		set => Set(ref field, value);
	}

	/// <summary>
	/// Whether the toolbar is in use, which holds the panel at full strength: a pointer mode on, the Delay tool
	/// busy, or Magnify on. The pointer being over the panel counts too, and the toolbar adds that itself.
	/// </summary>
	public bool Busy => Mode != PointerMode.Idle || TimerBusy || Zoom != ZoomKind.Off;

	/// <summary>The mode as the wire names it.</summary>
	public string ModeName => Mode switch
	{
		PointerMode.Select => "select",
		PointerMode.Rulers => "rulers",
		_ => "idle",
	};

	/// <summary>Asks every listener to draw again without a property having changed, for a tool whose own rule for a chip turned on something kept elsewhere.</summary>
	public void Refresh() => Changed?.Invoke();

	private void Set<T>(ref T field, T value)
	{
		if (EqualityComparer<T>.Default.Equals(field, value)) return;

		field = value;
		Changed?.Invoke();
	}
}
