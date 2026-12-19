// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Test;

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DiffPlex.DiffBuilder.Model;
using ktsu.BlastMerge.Models;
using ktsu.BlastMerge.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests that every diff view, not only the unified diff, tells apart files that differ only in
/// line endings or in their final newline, and shows no line past the end of a file (#67).
/// </summary>
[TestClass]
public class LineEndingDiffViewTests : MockFileSystemTestBase
{
	private const string LineEndingsOnly = "Files differ only in line endings: CRLF vs LF";

	/// <summary>
	/// A CRLF file and its LF copy differ in no line, and the views that find no changed line say
	/// the difference is in line endings rather than nothing.
	/// </summary>
	[TestMethod]
	public void CrlfVersusLf_EveryViewReportsLineEndingDifference()
	{
		string file1 = CreateFile("a/x.txt", "a\r\nb\r\n");
		string file2 = CreateFile("b/x.txt", "a\nb\n");

		Assert.IsEmpty(FileDiffer.FindDifferences(file1, file2));
		Assert.AreEqual(LineEndingsOnly, DiffPlexDiffer.DescribeDifferenceWithoutChangedLines(file1, file2));

		Collection<ColoredDiffLine> colored = FileDiffer.GenerateColoredDiff(file1, file2, [], []);
		Assert.AreSequenceEqual(
			[$"--- {file1}", $"+++ {file2}", " a", " b", LineEndingsOnly],
			colored.Select(line => line.Content).ToList());

		Collection<ColoredDiffLine> summary = DiffPlexDiffer.GenerateChangeSummary(file1, file2);
		Assert.AreSequenceEqual(
			[$"--- {file1}", $"+++ {file2}", LineEndingsOnly],
			summary.Select(line => line.Content).ToList());
	}

	/// <summary>
	/// Byte-identical files have no difference to describe.
	/// </summary>
	[TestMethod]
	public void IdenticalFiles_DescribeNoDifference()
	{
		string file1 = CreateFile("a/x.txt", "a\nb\n");
		string file2 = CreateFile("b/x.txt", "a\nb\n");

		Assert.IsNull(DiffPlexDiffer.DescribeDifferenceWithoutChangedLines(file1, file2));
		Assert.AreSequenceEqual(
			[$"--- {file1}", $"+++ {file2}", " a", " b"],
			DiffPlexDiffer.GenerateColoredDiff(file1, file2).Select(line => line.Content).ToList());
	}

	/// <summary>
	/// Files with a changed line have a line diff, so there is nothing else to describe.
	/// </summary>
	[TestMethod]
	public void ChangedLine_DescribesNoOtherDifference()
	{
		string file1 = CreateFile("a/x.txt", "a\r\nb\r\n");
		string file2 = CreateFile("b/x.txt", "a\nc\n");

		Assert.IsNull(DiffPlexDiffer.DescribeDifferenceWithoutChangedLines(file1, file2));
	}

	/// <summary>
	/// A missing final newline is a change to the last line, not a deleted line past the end.
	/// </summary>
	[TestMethod]
	public void MissingFinalNewline_IsChangeToLastLine()
	{
		string file1 = CreateFile("a/x.txt", "a\nb\n");
		string file2 = CreateFile("b/x.txt", "a\nb");

		IReadOnlyCollection<LineDifference> differences = FileDiffer.FindDifferences(file1, file2);
		LineDifference difference = differences.Single();
		Assert.AreEqual(LineDifferenceType.Modified, difference.Type);
		Assert.AreEqual(2, difference.LineNumber1);
		Assert.AreEqual(2, difference.LineNumber2);
		Assert.AreEqual("b", difference.Content1);
		Assert.AreEqual("b", difference.Content2);

		Assert.AreSequenceEqual(
			[$"--- {file1}", $"+++ {file2}", " a", "-b", "+b", "\\ No newline at end of file"],
			FileDiffer.GenerateColoredDiff(file1, file2, [], []).Select(line => line.Content).ToList());
	}

	/// <summary>
	/// The colored diff of two newline-terminated files ends at their last line.
	/// </summary>
	[TestMethod]
	public void ColoredDiff_TerminatedFiles_HasNoTrailingBlankLine()
	{
		string file1 = CreateFile("a/x.txt", "a\nb\n");
		string file2 = CreateFile("b/x.txt", "a\nc\n");

		Assert.AreSequenceEqual(
			[$"--- {file1}", $"+++ {file2}", " a", "-b", "+c"],
			FileDiffer.GenerateColoredDiff(file1, file2, [], []).Select(line => line.Content).ToList());
	}

	/// <summary>
	/// The side-by-side model compares lines with their termination and shows no terminators.
	/// </summary>
	[TestMethod]
	public void SideBySide_MissingFinalNewline_MarksLastLineChanged()
	{
		string file1 = CreateFile("a/x.txt", "a\nb\n");
		string file2 = CreateFile("b/x.txt", "a\nb");

		SideBySideDiffModel model = DiffPlexDiffer.GenerateSideBySideDiff(file1, file2);

		Assert.AreSequenceEqual(["a", "b"], model.OldText.Lines.Select(line => line.Text).ToList());
		Assert.AreSequenceEqual(["a", "b"], model.NewText.Lines.Select(line => line.Text).ToList());
		Assert.AreEqual(ChangeType.Unchanged, model.OldText.Lines[0].Type);
		Assert.AreNotEqual(ChangeType.Unchanged, model.OldText.Lines[1].Type);
		Assert.AreNotEqual(ChangeType.Unchanged, model.NewText.Lines[1].Type);
	}

	/// <summary>
	/// The raw line diff used by the CLI's side-by-side view has no empty piece after a final
	/// line ending.
	/// </summary>
	[TestMethod]
	public void CreateLineDiffs_TerminatedFiles_HasNoTrailingEmptyPiece()
	{
		string file1 = CreateFile("a/x.txt", "a\r\nb\r\n");
		string file2 = CreateFile("b/x.txt", "a\nb\n");

		DiffPlex.Model.DiffResult diff = DiffPlexDiffer.CreateLineDiffs(file1, file2);

		Assert.IsEmpty(diff.DiffBlocks);
		Assert.AreSequenceEqual(["a", "b"], diff.PiecesOld.ToList());
		Assert.AreSequenceEqual(["a", "b"], diff.PiecesNew.ToList());
	}
}
