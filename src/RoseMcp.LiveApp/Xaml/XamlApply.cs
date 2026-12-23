using System.Diagnostics;

using Microsoft.Extensions.Logging;

using RoseMcp.Contracts;
using RoseMcp.Tap.Protocol;
using RoseMcp.XamlDiff;

namespace RoseMcp.LiveApp.Xaml;

/// <summary>
/// Applying an edit to the live tree, and remembering what the app was last told.
/// <para>
/// Separate from the questions because of what it owns rather than what it does. Reading a tree, a
/// selection or an element's properties keeps nothing: each is one message on the pipe and the
/// answer is the whole of it. An apply carries state between calls -- the markup last sent for each
/// file -- because a live edit is diffed against what the app was last told and never against what
/// is on disk, and a caller in the edit-to-live loop no longer holds what it just overwrote.
/// </para>
/// <para>
/// Every method here assumes the caller already holds the session's request lock, which is what the
/// <c>Core</c> in <see cref="ApplyEditsCore"/> says. One pipe carries one request and one reply at a
/// time, and the rule that keeps the choice of lock free rather than load-bearing is that a public
/// entry point takes it exactly once and everything below assumes it is held.
/// </para>
/// </summary>
internal sealed class XamlApply(XamlProviderSession provider, ILogger logger)
{
	private readonly XamlProviderSession _provider = provider;

	/// <summary>
	/// What the app was last told, per file. The baseline advances once anything in a batch took, whether or not
	/// the rest did, because a structural edit is not idempotent: re-sending an AddChild because
	/// something else in the batch failed puts a second copy of the element in on the attempt that
	/// works.
	/// </summary>
	private readonly XamlApplyBaseline _baselines = new();

	private TimeSpan Reply => _provider.Bounds.Snapshot;

	private string Unanswered(string request, string what) => XamlChannelBounds.Unanswered(request, what, Reply);

	internal LiveXamlApplyResult ApplyEditsCore(int pid, string? oldXaml, string? newXaml, string? filePath)
	{
		var (inputs, failure) = Resolve(pid, oldXaml, newXaml, filePath);
		if (failure is not null) return new LiveXamlApplyResult { Detail = failure };

		// Nothing to diff against, which is not a failure: the file's contents are the baseline from
		// here on, so the caller's next edit applies on its own. The note says which reason it was.
		if (inputs!.OldXaml is null)
		{
			return new LiveXamlApplyResult { Notes = inputs.Note is null ? [] : [inputs.Note] };
		}

		XamlDiffResult diff;
		try
		{
			diff = RoseMcp.XamlDiff.XamlDiff.Compute(inputs.OldXaml, inputs.NewXaml);
		}
		catch (Exception exception)
		{
			return new LiveXamlApplyResult { Detail = $"Could not diff the XAML: {exception.Message}" };
		}

		// The target goes to the provider exactly as the diff wrote it, `#name` or path alike: whether an
		// address resolves is a question about the live tree, so it is asked where the live tree is.
		//
		// An addition is the one edit that is not a single command. There is no way to apply markup --
		// CreateInstance builds one object from a type name -- so the subtree is taken apart into build
		// steps and sent as several commands, and this edit's outcome is the outcome of all of them. The
		// taking apart lives in the diff library, which is pure and unit tested; doing it here would put
		// the fiddliest part of this somewhere no unit test can reach.
		var commands = new List<string>();
		var plans = new List<(XamlEdit Edit, List<string> Keys, string? Unserved)>();
		var notes = new List<string>();
		if (inputs.Note is not null) notes.Add(inputs.Note);
		notes.AddRange(diff.Notes);

		// Connected before the commands are built rather than after, because what the tap declared decides
		// which edits are sent at all: one it does not apply is reported as not served and never reaches it,
		// and the rest are applied as usual.
		XamlProviderPipe? pipe = null;
		if (diff.Edits.Count > 0)
		{
			string? unready;
			(pipe, unready) = _provider.Connect(pid);
			if (pipe is null) return new LiveXamlApplyResult { Detail = unready };
			if (_provider.Unserved(pipe, TapCommands.Apply) is { } unserved) return new LiveXamlApplyResult { Detail = unserved };
		}

		// One run of slot numbers for the whole batch, so no two things it builds share a slot.
		var slots = 0;
		foreach (var edit in diff.Edits)
		{
			var keys = new List<string>();
			var target = WireTarget(edit.Target, diff.RootClass);

			if (!pipe!.Capabilities.Serves(TapCommands.Apply, edit.Kind.ToString()))
			{
				plans.Add((edit, keys, $"not served: the {_provider.TapName} tap does not apply {edit.Kind} edits"));
				continue;
			}

			if (edit.Kind is XamlEditKind.SetProperty or XamlEditKind.ClearProperty or XamlEditKind.RemoveChild)
			{
				var property = edit.Property ?? string.Empty;
				commands.Add(XamlProviderWire.Line(XamlProviderWire.Op(edit.Kind), target, property, edit.ValueType ?? string.Empty, edit.Value ?? string.Empty, string.Empty, 0));
				keys.Add(XamlProviderWire.Key(XamlProviderWire.Op(edit.Kind), target, property, string.Empty));
			}
			else if (edit.Kind is XamlEditKind.AddChild && edit.Payload is { } payload)
			{
				try
				{
					var steps = XamlMaterialiser.Steps(payload, target, edit.Index ?? 0, slots);
					slots += Built(steps);
					foreach (var step in steps)
					{
						var (line, key) = XamlProviderWire.Command(step);
						commands.Add(line);
						keys.Add(key);
					}
				}
				catch (Exception exception)
				{
					keys.Clear();
					notes.Add($"The element added under {edit.Target} could not be taken apart into build steps: {exception.Message}");
				}
			}
			else if (edit.Kind is XamlEditKind.SetResource && edit.Payload is { } resource)
			{
				// A resource is built the same way an added element is and then put somewhere else:
				// behind a key rather than into a parent's children. So the same steps run, minus the
				// attach, and one ReplaceResource finishes it.
				try
				{
					var steps = XamlMaterialiser.Unattached(resource, slots);
					slots += Built(steps);
					foreach (var step in steps)
					{
						var (line, key) = XamlProviderWire.Command(step);
						commands.Add(line);
						keys.Add(key);
					}

					var name = edit.Property ?? string.Empty;
					commands.Add(XamlProviderWire.Line("ReplaceResource", target, name, string.Empty, string.Empty, steps[0].Target, 0));
					keys.Add(XamlProviderWire.Key("ReplaceResource", target, name, steps[0].Target));
				}
				catch (Exception exception)
				{
					keys.Clear();
					notes.Add($"The resource '{edit.Property}' on {edit.Target} could not be taken apart into build steps: {exception.Message}");
				}
			}

			plans.Add((edit, keys, null));
		}

		var outcomes = new Dictionary<string, XamlApplyRow>(StringComparer.Ordinal);
		if (commands.Count > 0)
		{
			var request = "apply\n" + string.Join("\n", commands);
			var served = pipe!.Request(request, Reply);
			if (served is null)
			{
				// Not retried anywhere, and the baseline is deliberately left where it was. A structural
				// edit is not idempotent, and a missing reply cannot tell "never ran" from "ran, and the
				// answer was lost" -- so resending would put a second copy of everything this batch adds
				// into the app. The message says what that costs the caller.
				return new LiveXamlApplyResult
				{
					Detail = Unanswered(request, "a batch of edits to be applied")
						+ " Applying the same change again could therefore add a second copy of anything this one "
						+ "was adding.",
				};
			}

			outcomes = XamlProviderWire.ParseApplyResults(served.Split('\n', StringSplitOptions.RemoveEmptyEntries));
			logger.LogInformation("Applied {Count} XAML command(s) to pid {Pid} over the pipe.", commands.Count, pid);
		}

		// Advanced once anything took, even if not every edit did, and that is the deliberate half: re-sending a
		// structural edit because something else in the batch failed would duplicate the elements that did go in.
		// Where nothing took -- every edit refused, or a batch withdrawn because the UI thread was busy -- the app
		// still holds what it held, so the baseline stays and applying the file again sends the same edits.
		var nothingTook = commands.Count > 0 && !outcomes.Values.Any(row => row.Status == "applied" && !row.Target.StartsWith('$'));
		if (inputs.SourcePath is not null && !nothingTook) _baselines.Advance(inputs.SourcePath, inputs.NewXaml);
		if (inputs.SourcePath is not null && nothingTook)
		{
			notes.Add("Nothing in this apply changed the app, so applying the same file again tries the same edits again.");
		}

		var results = new List<LiveXamlEditResult>();
		foreach (var (edit, keys, unserved) in plans)
		{
			results.Add(new LiveXamlEditResult
			{
				Kind = edit.Kind.ToString(),
				Target = edit.Target,
				Property = edit.Property,
				Value = edit.Value,
				Status = unserved ?? XamlProviderWire.Outcome(keys, outcomes),
				Handle = XamlProviderWire.HandleOf(keys, outcomes, WireTarget(edit.Target, diff.RootClass)),
				OldValue = XamlProviderWire.OldValueOf(edit.Kind, keys, outcomes),
			});
		}

		// An edit that did not take is said in the notes as well as in its own row. The tool's contract is
		// that the notes list edits worked out and not applied, so an empty notes list reads as a clean
		// apply -- leaving the difference between applied and total as the only signal there was, which
		// is the one a caller following the documentation never looks at.
		foreach (var failed in results.Where(result => result.Status != "applied"))
		{
			var what = failed.Property is { Length: > 0 } property
				? $"{failed.Kind} '{property}' on {failed.Target}"
				: $"{failed.Kind} on {failed.Target}";

			notes.Add($"{what} was not applied: {failed.Status}.");
		}

		return new LiveXamlApplyResult
		{
			Applied = results.Count(result => result.Status == "applied"),
			Results = results,
			Notes = notes,
		};
	}

	/// <summary>
	/// An address as the WPF tap is sent it: under the class the markup declares, <c>App.SettingsWindow[*]/Grid[0]</c>
	/// or <c>App.SettingsWindow[*]/#Save</c>. Every window's file has the root address <c>Window[0]</c>, and two files may
	/// use one name, so without the class an edit to a window that is closed lands on whichever window is open and
	/// reports success. The other taps match a root by its own type and are sent the address as the diff wrote it, as
	/// is markup that declares no class.
	/// </summary>
	private string WireTarget(string target, string? rootClass)
	{
		if (rootClass is null || _provider.Stack?.Stack != XamlStack.Wpf) return target;

		var root = rootClass + "[*]";
		if (target.StartsWith('#')) return root + "/" + target;

		var slash = target.IndexOf('/');
		return slash < 0 ? root : root + target[slash..];
	}

	private static int Built(IReadOnlyList<XamlStep> steps) => steps.Count(step => step.Kind == XamlStepKind.Create);

	/// <summary>
	/// Works out what to diff, from what the caller gave, or names what is missing or contradictory.
	/// <para>
	/// There are three ways to ask, and the one this was built for is to name the file and nothing
	/// else. Two versions of the markup is the original shape, still honoured because a caller
	/// composing markup may have no file at all. A file plus an explicit old version is the escape
	/// hatch for the first apply after an edit this side never saw.
	/// </para>
	/// <para>
	/// A file plus a new version is refused rather than reconciled. Two answers to "what does it say
	/// now" is a question, and picking one silently is how a tool applies something convincingly and
	/// not what was asked.
	/// </para>
	/// </summary>
	private (ApplyInputs? Inputs, string? Error) Resolve(int pid, string? oldXaml, string? newXaml, string? filePath)
	{
		var hasFile = !string.IsNullOrWhiteSpace(filePath);
		var hasNew = !string.IsNullOrEmpty(newXaml);
		var hasOld = !string.IsNullOrEmpty(oldXaml);

		if (!hasFile)
		{
			if (!hasNew)
			{
				return (null, "Nothing to apply: pass filePath to apply what a XAML file now holds, or newXaml with "
					+ "oldXaml to apply markup that is not on disk.");
			}

			if (!hasOld)
			{
				return (null, "Nothing to diff against: pass filePath rather than newXaml and this side keeps track "
					+ "of what it has already applied to the file, or pass oldXaml alongside newXaml.");
			}

			return (new ApplyInputs { OldXaml = oldXaml, NewXaml = newXaml! }, null);
		}

		if (hasNew)
		{
			return (null, "filePath and newXaml both say what the markup is now, so pass one: filePath to apply what "
				+ "the file holds, newXaml to apply markup that is not on disk.");
		}

		string full;
		try
		{
			full = Path.GetFullPath(filePath!);
		}
		catch (Exception exception)
		{
			return (null, $"'{filePath}' is not a usable path: {exception.Message}");
		}

		if (!File.Exists(full)) return (null, $"There is no file at {full}.");

		string current;
		try
		{
			current = File.ReadAllText(full);
		}
		catch (Exception exception)
		{
			return (null, $"Could not read {full}: {exception.Message}");
		}

		// Refused rather than recorded, and this is the reason the check is worth its lines. A first
		// apply records what it read as the baseline for the next one, so recording markup that does
		// not parse would leave every apply after it diffing against something unparseable -- a call
		// reporting a parse error about a file the caller has since fixed, with nothing it can do to
		// say so.
		if (!RoseMcp.XamlDiff.XamlDiff.Parses(current, out var reason))
		{
			return (null, $"{full} is not markup this can diff, so nothing was recorded or applied: {reason}");
		}

		// An explicit old version wins over the baseline and still refreshes it. The caller is telling
		// this side something it had no way to know, and the applies after it should carry on from
		// there rather than needing to be told again.
		if (hasOld) return (new ApplyInputs { OldXaml = oldXaml, NewXaml = current, SourcePath = full }, null);

		var plan = _baselines.Prepare(full, current, AgeOf(pid, full));

		return (new ApplyInputs { OldXaml = plan.OldXaml, NewXaml = current, SourcePath = full, Note = plan.Note }, null);
	}

	/// <summary>
	/// What can be said about a file's last write against the moment the target started running. It
	/// decides only the note on a first apply, and says "cannot tell" rather than assuming: "changed
	/// since the app started" is a claim about the file, and a process that will not give its start
	/// time is no evidence either way.
	/// </summary>
	private static XamlBaselineAge AgeOf(int pid, string path)
	{
		try
		{
			using var process = Process.GetProcessById(pid);

			return File.GetLastWriteTimeUtc(path) > process.StartTime.ToUniversalTime()
				? XamlBaselineAge.ChangedSinceTargetStarted
				: XamlBaselineAge.UnchangedSinceTargetStarted;
		}
		catch (Exception)
		{
			return XamlBaselineAge.Unknown;
		}
	}

	/// <summary>What an apply will diff, once the ways of asking for it have been reconciled.</summary>
	private sealed record ApplyInputs
	{
		/// <summary>Null when there is nothing to diff against; <see cref="Note"/> then says why.</summary>
		public string? OldXaml { get; init; }

		public required string NewXaml { get; init; }

		/// <summary>The file the markup came from, when it came from one. Keys the baseline.</summary>
		public string? SourcePath { get; init; }

		public string? Note { get; init; }
	}
}
