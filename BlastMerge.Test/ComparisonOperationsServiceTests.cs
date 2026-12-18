// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Test;

using System;
using System.IO;
using ktsu.BlastMerge.Cli.Services.Common;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests for <see cref="ComparisonOperationsService"/>.
/// </summary>
[TestClass]
[DoNotParallelize]
public class ComparisonOperationsServiceTests : ConsoleTestBase
{
	private string left = string.Empty;
	private string right = string.Empty;

	/// <summary>
	/// Creates two directories with an identical file, a modified file, and a file unique to each.
	/// </summary>
	[TestInitialize]
	public void CreateDirectories()
	{
		left = Path.Join(TempDirectory, "left");
		right = Path.Join(TempDirectory, "right");
		WriteFile(Path.Join("left", "same.txt"), "identical\n");
		WriteFile(Path.Join("right", "same.txt"), "identical\n");
		WriteFile(Path.Join("left", "changed.txt"), "one\ntwo\nthree\n");
		WriteFile(Path.Join("right", "changed.txt"), "one\nTWO\nthree\nfour\n");
		WriteFile(Path.Join("left", "leftonly.txt"), "left");
		WriteFile(Path.Join("right", "rightonly.txt"), "right");
		WriteFile(Path.Join("left", "nested", "deep.txt"), "deep");
	}

	/// <summary>
	/// Comparing directories counts each category of file.
	/// </summary>
	[TestMethod]
	public void CompareDirectories_ReportsEachCategory()
	{
		Input.PushTextWithEnter("n");

		ComparisonOperationsService.CompareDirectories(left, right, "*.txt", recursive: false);

		StringAssert.Contains(Output, "Identical Files");
		StringAssert.Contains(Output, "same.txt");
		StringAssert.Contains(Output, "Modified Files");
		StringAssert.Contains(Output, "changed.txt");
		StringAssert.Contains(Output, "leftonly.txt");
		StringAssert.Contains(Output, "rightonly.txt");
		Assert.DoesNotContain("deep.txt", Output);
	}

	/// <summary>
	/// File names with brackets are printed literally in the comparison table's examples.
	/// </summary>
	[TestMethod]
	public void CompareDirectories_BracketedFileNames_AreRenderedLiterally()
	{
		WriteFile(Path.Join("left", "[id].tsx"), "same");
		WriteFile(Path.Join("right", "[id].tsx"), "same");
		WriteFile(Path.Join("left", "[slug].tsx"), "left");
		WriteFile(Path.Join("right", "[slug].tsx"), "right");
		WriteFile(Path.Join("left", "[left].tsx"), "left");
		WriteFile(Path.Join("right", "[right].tsx"), "right");
		Input.PushTextWithEnter("n");

		ComparisonOperationsService.CompareDirectories(left, right, "*.tsx", recursive: false);

		StringAssert.Contains(Output, "[id].tsx");
		StringAssert.Contains(Output, "[slug].tsx");
		StringAssert.Contains(Output, "[left].tsx");
		StringAssert.Contains(Output, "[right].tsx");
	}

	/// <summary>
	/// Asking for detail on a modified file whose name contains markup brackets shows its name as text.
	/// </summary>
	[TestMethod]
	public void CompareDirectories_BracketedModifiedFile_DetailRuleIsRenderedLiterally()
	{
		WriteFile(Path.Join("left", "[id].tsx"), "a");
		WriteFile(Path.Join("right", "[id].tsx"), "b");
		Input.PushTextWithEnter("y");

		ComparisonOperationsService.CompareDirectories(left, right, "*.tsx", recursive: false);

		StringAssert.Contains(Output, "Differences: [id].tsx");
		StringAssert.Contains(Output, "Change Summary");
	}

	/// <summary>
	/// A recursive comparison includes files in subdirectories.
	/// </summary>
	[TestMethod]
	public void CompareDirectories_Recursive_IncludesSubdirectories()
	{
		Input.PushTextWithEnter("n");

		ComparisonOperationsService.CompareDirectories(left, right, "*.txt", recursive: true);

		StringAssert.Contains(Output, "deep.txt");
	}

	/// <summary>
	/// Asking for detail on modified files shows a change summary for each.
	/// </summary>
	[TestMethod]
	public void CompareDirectories_DetailRequested_ShowsChangeSummary()
	{
		Input.PushTextWithEnter("y");

		ComparisonOperationsService.CompareDirectories(left, right, "*.txt", recursive: false);

		StringAssert.Contains(Output, "Differences: changed.txt");
		StringAssert.Contains(Output, "Change Summary");
	}

	/// <summary>
	/// The detail for a modified file lists its changed lines, not only how many there are.
	/// </summary>
	[TestMethod]
	public void CompareDirectories_DetailRequested_ListsChangedLines()
	{
		Input.PushTextWithEnter("y");

		ComparisonOperationsService.CompareDirectories(left, right, "*.txt", recursive: false);

		StringAssert.Contains(Output, "two → TWO");
		StringAssert.Contains(Output, "+ Line 4: four");
	}

	/// <summary>
	/// When more files are modified than are shown in detail, the comparison says so.
	/// </summary>
	[TestMethod]
	public void CompareDirectories_DetailRequestedForManyFiles_SaysHowManyWereShown()
	{
		for (int i = 0; i < 6; i++)
		{
			WriteFile(Path.Join("left", $"extra{i}.txt"), "a\n");
			WriteFile(Path.Join("right", $"extra{i}.txt"), "b\n");
		}

		Input.PushTextWithEnter("y");

		ComparisonOperationsService.CompareDirectories(left, right, "*.txt", recursive: false);

		StringAssert.Contains(Output, "Showed the first 5 of 7 modified files.");
	}

	/// <summary>
	/// Declining detail shows only the summary table.
	/// </summary>
	[TestMethod]
	public void CompareDirectories_DetailDeclined_ShowsOnlyTable()
	{
		Input.PushTextWithEnter("n");

		ComparisonOperationsService.CompareDirectories(left, right, "*.txt", recursive: false);

		StringAssert.Contains(Output, "Modified Files");
		Assert.DoesNotContain("Change Summary", Output);
	}

	/// <summary>
	/// With no modified files the user is not asked about detail.
	/// </summary>
	[TestMethod]
	public void CompareDirectories_NoModifiedFiles_DoesNotPrompt()
	{
		ComparisonOperationsService.CompareDirectories(left, right, "same.txt", recursive: false);

		StringAssert.Contains(Output, "Identical Files");
		Assert.DoesNotContain("Show detailed differences", Output);
	}

	/// <summary>
	/// The interactive directory comparison asks for both directories, a pattern and recursion, then waits.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoDirectories_ComparesEnteredDirectories()
	{
		Input.PushTextWithEnter(left);
		Input.PushTextWithEnter(right);
		Input.PushTextWithEnter("*.txt");
		Input.PushTextWithEnter("y"); // recursive
		Input.PushTextWithEnter("n"); // no detail
		PressAnyKey();

		ComparisonOperationsService.HandleCompareTwoDirectories();

		StringAssert.Contains(Output, "Compare Two Directories");
		StringAssert.Contains(Output, "deep.txt");
		StringAssert.Contains(Output, "Press any key to continue...");
	}

	/// <summary>
	/// Leaving the first directory empty cancels.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoDirectories_EmptyFirst_Cancels()
	{
		Input.PushKey(ConsoleKey.Enter);

		ComparisonOperationsService.HandleCompareTwoDirectories();

		StringAssert.Contains(Output, "Operation cancelled.");
		Assert.DoesNotContain("second directory", Output);
	}

	/// <summary>
	/// A first directory that does not exist is reported before the second is asked for.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoDirectories_MissingFirst_ReportsError()
	{
		Input.PushTextWithEnter(Path.Join(TempDirectory, "missing"));

		PressAnyKey();
		ComparisonOperationsService.HandleCompareTwoDirectories();

		StringAssert.Contains(Output, "First directory does not exist!");
		AssertWaitsAfter("First directory does not exist!");
		Assert.DoesNotContain("second directory", Output);
	}

	/// <summary>
	/// Leaving the second directory empty cancels.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoDirectories_EmptySecond_Cancels()
	{
		Input.PushTextWithEnter(left);
		Input.PushKey(ConsoleKey.Enter);

		ComparisonOperationsService.HandleCompareTwoDirectories();

		StringAssert.Contains(Output, "Operation cancelled.");
		Assert.DoesNotContain("file pattern", Output);
	}

	/// <summary>
	/// A second directory that does not exist is reported.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoDirectories_MissingSecond_ReportsError()
	{
		Input.PushTextWithEnter(left);
		Input.PushTextWithEnter(Path.Join(TempDirectory, "missing"));

		PressAnyKey();
		ComparisonOperationsService.HandleCompareTwoDirectories();

		StringAssert.Contains(Output, "Second directory does not exist!");
		AssertWaitsAfter("Second directory does not exist!");
		Assert.DoesNotContain("file pattern", Output);
	}

	/// <summary>
	/// Two identical files are reported as identical.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoSpecificFiles_IdenticalFiles_ReportsIdentical()
	{
		Input.PushTextWithEnter(Path.Join(left, "same.txt"));
		Input.PushTextWithEnter(Path.Join(right, "same.txt"));
		PressAnyKey();

		ComparisonOperationsService.HandleCompareTwoSpecificFiles();

		StringAssert.Contains(Output, "Compare Two Specific Files");
		StringAssert.Contains(Output, "Files are identical!");
	}

	/// <summary>
	/// Two different files are reported as different, and the chosen diff format is shown.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoSpecificFiles_DifferentFiles_ShowsChosenDiff()
	{
		Input.PushTextWithEnter(Path.Join(left, "changed.txt"));
		Input.PushTextWithEnter(Path.Join(right, "changed.txt"));
		SelectIndex(0); // change summary
		PressAnyKey();

		ComparisonOperationsService.HandleCompareTwoSpecificFiles();

		StringAssert.Contains(Output, "Files are different.");
		StringAssert.Contains(Output, "Change Summary");
	}

	/// <summary>
	/// Leaving the first file empty cancels.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoSpecificFiles_EmptyFirst_Cancels()
	{
		Input.PushKey(ConsoleKey.Enter);

		ComparisonOperationsService.HandleCompareTwoSpecificFiles();

		StringAssert.Contains(Output, "Operation cancelled.");
		Assert.DoesNotContain("second file", Output);
	}

	/// <summary>
	/// A first file that does not exist is reported before the second is asked for.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoSpecificFiles_MissingFirst_ReportsError()
	{
		Input.PushTextWithEnter(Path.Join(TempDirectory, "missing.txt"));

		PressAnyKey();
		ComparisonOperationsService.HandleCompareTwoSpecificFiles();

		StringAssert.Contains(Output, "First file does not exist!");
		AssertWaitsAfter("First file does not exist!");
		Assert.DoesNotContain("second file", Output);
	}

	/// <summary>
	/// Leaving the second file empty cancels.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoSpecificFiles_EmptySecond_Cancels()
	{
		Input.PushTextWithEnter(Path.Join(left, "same.txt"));
		Input.PushKey(ConsoleKey.Enter);

		ComparisonOperationsService.HandleCompareTwoSpecificFiles();

		StringAssert.Contains(Output, "Operation cancelled.");
		Assert.DoesNotContain("identical", Output);
	}

	/// <summary>
	/// A second file that does not exist is reported.
	/// </summary>
	[TestMethod]
	public void HandleCompareTwoSpecificFiles_MissingSecond_ReportsError()
	{
		Input.PushTextWithEnter(Path.Join(left, "same.txt"));
		Input.PushTextWithEnter(Path.Join(TempDirectory, "missing.txt"));

		PressAnyKey();
		ComparisonOperationsService.HandleCompareTwoSpecificFiles();

		StringAssert.Contains(Output, "Second file does not exist!");
		AssertWaitsAfter("Second file does not exist!");
	}

	/// <summary>
	/// Asserts that a key press is asked for after <paramref name="message"/>, so the message is not
	/// cleared from the screen before it can be read.
	/// </summary>
	/// <param name="message">The message that must stay on screen.</param>
	private void AssertWaitsAfter(string message)
	{
		int messageIndex = Output.IndexOf(message, StringComparison.Ordinal);
		Assert.IsGreaterThanOrEqualTo(0, messageIndex, Output);
		Assert.IsGreaterThan(messageIndex, Output.IndexOf("Press any key", messageIndex, StringComparison.Ordinal), Output);
	}
}
