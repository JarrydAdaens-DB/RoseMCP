using System.Reflection;

using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// Every command this tap serves, found once by reflection over this assembly's <see cref="TapCommand"/>
/// classes, and the capability line they add up to.
/// <para>
/// Found rather than listed, so two people adding two commands touch two new files and nothing shared. A class
/// is a command by deriving from <see cref="TapCommand"/>, being concrete and having a constructor with no
/// arguments; that is the whole of registering one.
/// </para>
/// </summary>
internal static class TapCommandTable
{
	private static readonly TapCommand[] All = Discover();

	/// <summary>The commands, ordered by verb so the order never depends on how reflection listed them.</summary>
	public static IReadOnlyList<TapCommand> Commands => All;

	/// <summary>The line the greeting declares: every command's <see cref="TapCommand.Capabilities"/>, merged.</summary>
	public static TapCapabilities Capabilities { get; } = TapCapabilities.Of([.. All.SelectMany(command => command.Capabilities)]);

	/// <summary>The command answering <paramref name="request"/>, or null where none does.</summary>
	public static TapCommand? Find(string request) => All.FirstOrDefault(command => command.Matches(request));

	/// <summary>Has every command forget what it holds for the session that is ending.</summary>
	public static void EndSession()
	{
		foreach (var command in All)
		{
			try
			{
				command.EndSession();
			}
			catch (Exception exception)
			{
				TapLog.Write($"{command.GetType().Name} failed to end its session: {exception}");
			}
		}
	}

	private static TapCommand[] Discover()
	{
		var commands = typeof(TapCommand).Assembly.GetTypes()
			.Where(type => type is { IsAbstract: false, IsClass: true } && type.IsSubclassOf(typeof(TapCommand)))
			.Where(type => type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes) is not null)
			.Select(type => (TapCommand)Activator.CreateInstance(type, nonPublic: true)!)
			.OrderBy(command => command.Verb, StringComparer.Ordinal)
			.ToArray();

		foreach (var duplicate in commands.GroupBy(command => command.Verb, StringComparer.Ordinal).Where(group => group.Count() > 1))
		{
			TapLog.Write($"More than one command answers '{duplicate.Key}': {string.Join(", ", duplicate.Select(command => command.GetType().Name))}. The first serves it.");
		}

		return commands;
	}
}
