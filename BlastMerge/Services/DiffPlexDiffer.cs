// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Services;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using DiffPlex;
using DiffPlex.Chunkers;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using DiffPlex.Model;
using ktsu.BlastMerge.Models;

/// <summary>
/// Provides diffing functionality using DiffPlex library
/// </summary>
public static class DiffPlexDiffer
{
	private static readonly Differ Differ = new();
	private static readonly InlineDiffBuilder InlineDiffBuilder = new(Differ);
	private const string FilesNotFoundMessage = "One or both files do not exist";
	private const string NoNewlineAtEndOfFile = "\\ No newline at end of file";

	/// <summary>
	/// Checks if two files are identical
	/// </summary>
	/// <param name="file1">First file path</param>
	/// <param name="file2">Second file path</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to <see cref="FileSystemProvider.Current"/>)</param>
	/// <returns>True if files are identical, false otherwise</returns>
	public static bool AreFilesIdentical(string file1, string file2, IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		fileSystem ??= FileSystemProvider.Current;

		if (!fileSystem.File.Exists(file1) || !fileSystem.File.Exists(file2))
		{
			return false;
		}

		// Identical means byte-identical, which is the rule the hash grouping in the merge flow uses.
		// A line diff would normalise line endings and a missing final newline away, so a pair the
		// directory view called identical could still be offered as two versions to merge.
		return FileHasher.ComputeFileHash(file1, fileSystem) == FileHasher.ComputeFileHash(file2, fileSystem);
	}

	/// <summary>
	/// Reads both sides of a comparison in a form that can be diffed as text.
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <returns>The content of each side, or a stand-in for each when either side is binary</returns>
	/// <remarks>
	/// Binary content is never decoded. Each side is represented by its content hash instead, so two
	/// binary files compare equal exactly when their bytes are equal, and a diff between them reports
	/// that they differ without inventing lines that the file never contained. Decoding them as UTF-8
	/// would be worse than useless here: it splits the byte stream wherever a 0x0A happens to fall and
	/// replaces every invalid sequence with U+FFFD, so the "lines" shown would not be in the file.
	/// </remarks>
	private static (string Content1, string Content2) ReadComparableContent(string file1, string file2)
	{
		IFileSystem fileSystem = FileSystemProvider.Current;

		return BinaryContentDetector.IsBinaryFile(file1, fileSystem) || BinaryContentDetector.IsBinaryFile(file2, fileSystem)
			? (DescribeBinaryContent(file1, fileSystem), DescribeBinaryContent(file2, fileSystem))
			: (fileSystem.File.ReadAllText(file1), fileSystem.File.ReadAllText(file2));
	}

	/// <summary>
	/// Describes binary content by its hash, standing in for content that must not be decoded.
	/// </summary>
	/// <param name="filePath">Path to the file to describe</param>
	/// <param name="fileSystem">File system abstraction</param>
	/// <returns>A single-line description of the file's content</returns>
	private static string DescribeBinaryContent(string filePath, IFileSystem fileSystem) =>
		$"Binary content ({FileHasher.ComputeFileHash(filePath, fileSystem)})";

	/// <summary>
	/// Creates a line-by-line diff between two files
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <returns>DiffResult containing the differences</returns>
	/// <exception cref="ArgumentNullException">Thrown when file1 or file2 is null</exception>
	/// <exception cref="FileNotFoundException">Thrown when one or both files do not exist</exception>
	public static DiffResult CreateLineDiffs(string file1, string file2)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		IFileSystem fileSystem = FileSystemProvider.Current;

		if (!fileSystem.File.Exists(file1) || !fileSystem.File.Exists(file2))
		{
			throw new FileNotFoundException("One or both files do not exist");
		}

		(string content1, string content2) = ReadComparableContent(file1, file2);

		return CreateTerminatedLineDiffs(content1, content2);
	}

	/// <summary>
	/// Describes how two files differ when no line of theirs does: in line endings, or in encoding
	/// or byte order mark
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <returns>
	/// A single line explaining the difference, or <see langword="null"/> when the files are
	/// identical or at least one of their lines differs
	/// </returns>
	/// <remarks>
	/// The line diffs compare each line's text and whether it is terminated, not the style of its
	/// terminator, so a CRLF file and its LF copy differ in no line although their bytes differ.
	/// A view that finds no changed line uses this to say so, rather than calling the files identical.
	/// </remarks>
	/// <exception cref="ArgumentNullException">Thrown when file1 or file2 is null</exception>
	/// <exception cref="FileNotFoundException">Thrown when one or both files do not exist</exception>
	public static string? DescribeDifferenceWithoutChangedLines(string file1, string file2)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		IFileSystem fileSystem = FileSystemProvider.Current;

		if (!fileSystem.File.Exists(file1) || !fileSystem.File.Exists(file2))
		{
			throw new FileNotFoundException(FilesNotFoundMessage);
		}

		if (AreFilesIdentical(file1, file2, fileSystem))
		{
			return null;
		}

		(string content1, string content2) = ReadComparableContent(file1, file2);

		return CreateTerminatedLineDiffs(content1, content2).DiffBlocks.Count == 0
			? DescribeContentDifferenceWithoutChangedLines(file1, file2, content1, content2, fileSystem)
			: null;
	}

	/// <summary>
	/// Describes a difference between two files that is in no line's text or termination
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <param name="content1">Content of the first file</param>
	/// <param name="content2">Content of the second file</param>
	/// <param name="fileSystem">File system abstraction</param>
	/// <returns>A single line explaining the difference</returns>
	private static string DescribeContentDifferenceWithoutChangedLines(string file1, string file2, string content1, string content2, IFileSystem fileSystem) =>
		content1 == content2
			? DescribeEncodingDifference(file1, file2, fileSystem)
			: DescribeLineEndingDifference(content1, content2);

	/// <summary>
	/// Describes a difference between two files whose decoded text is the same, so only their bytes
	/// differ: in the UTF-8 byte order mark, or otherwise in encoding
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <param name="fileSystem">File system abstraction</param>
	/// <returns>A single line explaining the difference</returns>
	private static string DescribeEncodingDifference(string file1, string file2, IFileSystem fileSystem)
	{
		bool bom1 = Utf8BomDetector.HasUtf8Bom(file1, fileSystem);
		bool bom2 = Utf8BomDetector.HasUtf8Bom(file2, fileSystem);

		return bom1 == bom2
			? "Files differ only in encoding or byte order mark"
			: $"Files differ only in encoding: {NameUtf8Encoding(bom1)} vs {NameUtf8Encoding(bom2)}";
	}

	/// <summary>
	/// Names a UTF-8 encoding by whether it carries the byte order mark, the way editors do
	/// </summary>
	/// <param name="hasBom">Whether the file starts with the UTF-8 byte order mark</param>
	/// <returns>"UTF-8 with BOM" or "UTF-8"</returns>
	private static string NameUtf8Encoding(bool hasBom) => hasBom ? "UTF-8 with BOM" : "UTF-8";

	/// <summary>
	/// Diffs two contents line by line, comparing each line together with whether it is terminated
	/// </summary>
	/// <param name="content1">Content of the first file</param>
	/// <param name="content2">Content of the second file</param>
	/// <returns>The diff, with each piece's terminator removed</returns>
	/// <remarks>
	/// A last line that gains or loses its final newline is a changed line, and no empty piece is
	/// reported after a final line ending, so no line past the end of either file is shown.
	/// </remarks>
	private static DiffResult CreateTerminatedLineDiffs(string content1, string content2)
	{
		DiffResult diff = Differ.CreateDiffs(content1, content2, ignoreWhiteSpace: false, ignoreCase: false, TerminatedLineChunker.Instance);

		return new DiffResult(
			[.. diff.PiecesOld.Select(StripTerminator)],
			[.. diff.PiecesNew.Select(StripTerminator)],
			[.. diff.DiffBlocks]);
	}

	/// <summary>
	/// Removes the "\n" that <see cref="TerminatedLineChunker"/> leaves on a terminated line
	/// </summary>
	/// <param name="line">The line</param>
	/// <returns>The line without its terminator</returns>
	private static string StripTerminator(string line) =>
		line.EndsWith('\n') ? line[..^1] : line;

	/// <summary>
	/// Generates a unified diff between two files
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <param name="contextLines">Number of context lines to include</param>
	/// <returns>Unified diff as a string</returns>
	/// <exception cref="ArgumentNullException">Thrown when file1 or file2 is null</exception>
	/// <exception cref="FileNotFoundException">Thrown when one or both files do not exist</exception>
	public static string GenerateUnifiedDiff(string file1, string file2, int contextLines = 3)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		IFileSystem fileSystem = FileSystemProvider.Current;

		if (!fileSystem.File.Exists(file1) || !fileSystem.File.Exists(file2))
		{
			throw new FileNotFoundException("One or both files do not exist");
		}

		(string content1, string content2) = ReadComparableContent(file1, file2);

		if (content1 == content2 && !AreFilesIdentical(file1, file2, fileSystem))
		{
			// Reading as text drops a byte order mark, so files whose bytes differ only there decode to the
			// same text. An empty diff would call them identical, although the hash grouping keeps them apart.
			return string.Join(Environment.NewLine,
				$"--- {file1}",
				$"+++ {file2}",
				DescribeEncodingDifference(file1, file2, fileSystem));
		}

		return GenerateUnifiedDiffFromContent(content1, content2, file1, file2, contextLines);
	}

	/// <summary>
	/// Generates a unified diff from content strings
	/// </summary>
	/// <param name="content1">Content of the first file</param>
	/// <param name="content2">Content of the second file</param>
	/// <param name="file1">Path to the first file (for header)</param>
	/// <param name="file2">Path to the second file (for header)</param>
	/// <param name="contextLines">Number of context lines to include</param>
	/// <returns>Unified diff as a string</returns>
	private static string GenerateUnifiedDiffFromContent(string content1, string content2, string file1, string file2, int contextLines)
	{
		if (content1 == content2)
		{
			return string.Empty;
		}

		// Each line is compared together with whether it is terminated, so a last line that gains or
		// loses its final newline is a changed line, as it is to diff -u. Terminators are compared as
		// "\n" whatever their style, so a CRLF file and its LF copy differ in no line; the note below
		// reports that difference instead. Whitespace must be significant here, because ignoring it
		// trims the terminator off every line before comparing.
		DiffPaneModel diff = InlineDiffBuilder.BuildDiffModel(content1, content2, ignoreWhitespace: false, ignoreCase: false, TerminatedLineChunker.Instance);

		List<string> result =
		[
			$"--- {file1}",
			$"+++ {file2}"
		];

		ProcessDiffLines(diff.Lines, result, contextLines);

		if (result.Count == 2)
		{
			// The contents differ but no line does, so only the line-ending style differs
			result.Add(DescribeLineEndingDifference(content1, content2));
		}

		return string.Join(Environment.NewLine, result);
	}

	/// <summary>
	/// Describes a difference between two contents that is only in their line-ending style
	/// </summary>
	/// <param name="content1">Content of the first file</param>
	/// <param name="content2">Content of the second file</param>
	/// <returns>A single line explaining the difference</returns>
	private static string DescribeLineEndingDifference(string content1, string content2)
	{
		string lineEnding1 = LineEndingDetector.Detect(content1);
		string lineEnding2 = LineEndingDetector.Detect(content2);

		return lineEnding1 == lineEnding2
			? "Files differ only in line endings"
			: $"Files differ only in line endings: {NameLineEnding(lineEnding1)} vs {NameLineEnding(lineEnding2)}";
	}

	/// <summary>
	/// Names a line-ending style the way editors and git do
	/// </summary>
	/// <param name="lineEnding">The line ending</param>
	/// <returns>CRLF, LF or CR</returns>
	private static string NameLineEnding(string lineEnding) => lineEnding switch
	{
		LineEndingDetector.CarriageReturnLineFeed => "CRLF",
		LineEndingDetector.CarriageReturn => "CR",
		_ => "LF",
	};

	/// <summary>
	/// Processes diff lines and builds unified diff hunks
	/// </summary>
	/// <param name="lines">Diff lines to process</param>
	/// <param name="result">Result list to add hunks to</param>
	/// <param name="contextLines">Number of context lines</param>
	private static void ProcessDiffLines(IEnumerable<DiffPiece> lines, List<string> result, int contextLines)
	{
		List<DiffEntry> entries = BuildDiffEntries(lines);

		foreach ((int start, int end) in FindHunkRanges(entries, contextLines))
		{
			EmitHunk(entries, start, end, result);
		}
	}

	/// <summary>
	/// Flattens the diff into one entry per unified-diff body line, each carrying the line number it
	/// occupies in the old and/or new file
	/// </summary>
	/// <param name="lines">Diff lines to process</param>
	/// <returns>The diff body lines in order</returns>
	private static List<DiffEntry> BuildDiffEntries(IEnumerable<DiffPiece> lines)
	{
		List<DiffEntry> entries = [];
		int oldLine = 1;
		int newLine = 1;

		foreach (DiffPiece line in lines)
		{
			switch (line.Type)
			{
				case ChangeType.Unchanged:
					entries.Add(new DiffEntry(' ', line.Text, oldLine++, newLine++));
					break;

				case ChangeType.Deleted:
					entries.Add(new DiffEntry('-', line.Text, oldLine++, 0));
					break;

				case ChangeType.Inserted:
					entries.Add(new DiffEntry('+', line.Text, 0, newLine++));
					break;

				case ChangeType.Modified:
					// A modified line is a deletion and an insertion at the same position
					entries.Add(new DiffEntry('-', line.Text, oldLine++, 0));
					entries.Add(new DiffEntry('+', line.Text, 0, newLine++));
					break;

				case ChangeType.Imaginary:
					// Padding only, it occupies no line in either file
					break;

				default:
					entries.Add(new DiffEntry(' ', line.Text, oldLine++, newLine++));
					break;
			}
		}

		return entries;
	}

	/// <summary>
	/// Groups the changed entries into hunk ranges, each padded by up to <paramref name="contextLines"/>
	/// of context and merged with the next group when their context regions would meet or overlap
	/// </summary>
	/// <param name="entries">The diff body lines</param>
	/// <param name="contextLines">Number of context lines</param>
	/// <returns>Inclusive (start, end) index ranges into <paramref name="entries"/></returns>
	private static List<(int Start, int End)> FindHunkRanges(List<DiffEntry> entries, int contextLines)
	{
		int context = Math.Max(0, contextLines);
		List<(int Start, int End)> ranges = [];
		int hunkStart = -1;
		int lastChange = -1;

		for (int i = 0; i < entries.Count; i++)
		{
			if (!entries[i].IsChange)
			{
				continue;
			}

			if (hunkStart < 0)
			{
				hunkStart = i;
			}
			else if (i - lastChange - 1 > context * 2)
			{
				// The gap is wide enough that the two groups get their own hunks
				ranges.Add((Math.Max(0, hunkStart - context), Math.Min(entries.Count - 1, lastChange + context)));
				hunkStart = i;
			}

			lastChange = i;
		}

		if (hunkStart >= 0)
		{
			ranges.Add((Math.Max(0, hunkStart - context), Math.Min(entries.Count - 1, lastChange + context)));
		}

		return ranges;
	}

	/// <summary>
	/// Writes one hunk's header and body
	/// </summary>
	/// <param name="entries">The diff body lines</param>
	/// <param name="start">Inclusive start index of the hunk</param>
	/// <param name="end">Inclusive end index of the hunk</param>
	/// <param name="result">Result list to add the hunk to</param>
	private static void EmitHunk(List<DiffEntry> entries, int start, int end, List<string> result)
	{
		int oldCount = 0;
		int newCount = 0;
		int oldStart = 0;
		int newStart = 0;

		for (int i = start; i <= end; i++)
		{
			DiffEntry entry = entries[i];

			if (entry.Marker != '+')
			{
				oldCount++;
				if (oldStart == 0)
				{
					oldStart = entry.OldLine;
				}
			}

			if (entry.Marker != '-')
			{
				newCount++;
				if (newStart == 0)
				{
					newStart = entry.NewLine;
				}
			}
		}

		// A hunk that only inserts (or only deletes) has no line of its own on that side, so it is
		// anchored after the last line that does exist, which is what a zero length implies
		if (oldCount == 0)
		{
			oldStart = CountLinesBefore(entries, start, '+');
		}

		if (newCount == 0)
		{
			newStart = CountLinesBefore(entries, start, '-');
		}

		result.Add($"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@");

		for (int i = start; i <= end; i++)
		{
			result.Add($"{entries[i].Marker}{entries[i].Line}");

			if (!entries[i].IsTerminated)
			{
				result.Add(NoNewlineAtEndOfFile);
			}
		}
	}

	/// <summary>
	/// Counts how many lines one side of the diff has consumed before <paramref name="index"/>
	/// </summary>
	/// <param name="entries">The diff body lines</param>
	/// <param name="index">Exclusive end index</param>
	/// <param name="excludedMarker">The marker belonging to the other side of the diff</param>
	/// <returns>The number of lines on this side before the index</returns>
	private static int CountLinesBefore(List<DiffEntry> entries, int index, char excludedMarker)
	{
		int count = 0;

		for (int i = 0; i < index; i++)
		{
			if (entries[i].Marker != excludedMarker)
			{
				count++;
			}
		}

		return count;
	}

	/// <summary>
	/// Splits content into its lines, each ending in "\n" when it is terminated by a line ending of
	/// any style, and without the empty entry that the default chunker reports after a final line
	/// ending
	/// </summary>
	private sealed class TerminatedLineChunker : IChunker
	{
		/// <summary>
		/// Gets the shared instance
		/// </summary>
		public static TerminatedLineChunker Instance { get; } = new();

		/// <inheritdoc/>
		public IReadOnlyList<string> Chunk(string text)
		{
			string[] lines = LineEndingDetector.SplitLines(text);
			int terminatedCount = LineEndingDetector.EndsWithLineEnding(text) ? lines.Length : lines.Length - 1;

			for (int i = 0; i < terminatedCount; i++)
			{
				lines[i] += LineEndingDetector.LineFeed;
			}

			return lines;
		}
	}

	/// <summary>
	/// One line of a unified diff body, with the line number it occupies in each file
	/// </summary>
	/// <param name="Marker">The unified diff marker: a space, '-' or '+'</param>
	/// <param name="Text">The line's text, ending in "\n" when the line is terminated</param>
	/// <param name="OldLine">The 1-based line number in the old file, or 0 if the line is an insertion</param>
	/// <param name="NewLine">The 1-based line number in the new file, or 0 if the line is a deletion</param>
	private sealed record DiffEntry(char Marker, string Text, int OldLine, int NewLine)
	{
		/// <summary>
		/// Gets the line's text without its terminator
		/// </summary>
		public string Line => IsTerminated ? Text[..^1] : Text;

		/// <summary>
		/// Gets a value indicating whether the line is terminated by a line ending
		/// </summary>
		public bool IsTerminated => Text.EndsWith('\n');

		/// <summary>
		/// Gets a value indicating whether this line is a change rather than context
		/// </summary>
		public bool IsChange => Marker != ' ';
	}

	/// <summary>
	/// Generates colored diff lines for display
	/// </summary>
	/// <param name="file1">First file path</param>
	/// <param name="file2">Second file path</param>
	/// <returns>Collection of colored diff lines</returns>
	public static Collection<ColoredDiffLine> GenerateColoredDiff(string file1, string file2)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		IFileSystem fileSystem = FileSystemProvider.Current;

		if (!fileSystem.File.Exists(file1) || !fileSystem.File.Exists(file2))
		{
			throw new FileNotFoundException(FilesNotFoundMessage);
		}

		(string content1, string content2) = ReadComparableContent(file1, file2);

		// Lines are compared with whether they are terminated, as in the unified diff, so a missing
		// final newline is a changed last line and no blank line is shown past the end of the file.
		DiffPaneModel diff = InlineDiffBuilder.BuildDiffModel(content1, content2, ignoreWhitespace: false, ignoreCase: false, TerminatedLineChunker.Instance);
		Collection<ColoredDiffLine> result =
		[
			new($"--- {file1}", DiffColor.FileHeader),
			new($"+++ {file2}", DiffColor.FileHeader)
		];

		bool anyChange = false;

		foreach (DiffPiece? line in diff.Lines)
		{
			(string prefix, DiffColor color) = DescribeChange(line.Type);

			string text = line.Text ?? string.Empty;
			bool isTerminated = text.EndsWith('\n');
			result.Add(new ColoredDiffLine($"{prefix}{(isTerminated ? text[..^1] : text)}", color));

			if (color != DiffColor.Default)
			{
				anyChange = true;

				if (!isTerminated)
				{
					// The changed line is the last one and has no final newline, which is all that
					// tells it apart from a terminated line with the same text
					result.Add(new ColoredDiffLine(NoNewlineAtEndOfFile, color));
				}
			}
		}

		if (!anyChange && !AreFilesIdentical(file1, file2, fileSystem))
		{
			// The bytes differ but no line does, so say how rather than show an unchanged file
			result.Add(new ColoredDiffLine(DescribeContentDifferenceWithoutChangedLines(file1, file2, content1, content2, fileSystem), DiffColor.ChunkHeader));
		}

		return result;
	}

	/// <summary>
	/// Gets the marker and color a colored diff shows for a kind of change
	/// </summary>
	/// <param name="type">The kind of change</param>
	/// <returns>The line's prefix and color</returns>
	private static (string Prefix, DiffColor Color) DescribeChange(ChangeType type) => type switch
	{
		ChangeType.Deleted => ("-", DiffColor.Deletion),
		ChangeType.Inserted => ("+", DiffColor.Addition),
		ChangeType.Modified => ("~", DiffColor.ChunkHeader),
		ChangeType.Unchanged => (" ", DiffColor.Default),
		ChangeType.Imaginary => (" ", DiffColor.Default),
		_ => (" ", DiffColor.Default)
	};

	/// <summary>
	/// Finds differences between two files
	/// </summary>
	/// <param name="file1">First file path</param>
	/// <param name="file2">Second file path</param>
	/// <returns>Collection of line differences</returns>
	public static IReadOnlyCollection<LineDifference> FindDifferences(string file1, string file2)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		IFileSystem fileSystem = FileSystemProvider.Current;

		if (!fileSystem.File.Exists(file1) || !fileSystem.File.Exists(file2))
		{
			throw new FileNotFoundException(FilesNotFoundMessage);
		}

		(string content1, string content2) = ReadComparableContent(file1, file2);

		// Walk the diff blocks rather than the flattened inline diff. Each block is one contiguous
		// run of changes, so a deletion is only ever paired with an insertion from the same run.
		// Pairing across the whole file instead matched any deletion with any insertion that happened
		// to share its line number, reporting unrelated lines as a modification. Blocks arrive in
		// file order, so the result does too. Whitespace is significant, as it is everywhere else
		// a file is compared.
		// Lines are compared with whether they are terminated, so a missing final newline is a
		// change to the last line rather than a deleted empty line past the end of the file.
		DiffResult diff = CreateTerminatedLineDiffs(content1, content2);
		List<LineDifference> differences = [];

		foreach (DiffPlex.Model.DiffBlock block in diff.DiffBlocks)
		{
			int pairedCount = Math.Min(block.DeleteCountA, block.InsertCountB);

			for (int i = 0; i < pairedCount; i++)
			{
				int indexA = block.DeleteStartA + i;
				int indexB = block.InsertStartB + i;
				differences.Add(new LineDifference(indexA + 1, indexB + 1, diff.PiecesOld[indexA], diff.PiecesNew[indexB], LineDifferenceType.Modified));
			}

			for (int i = pairedCount; i < block.DeleteCountA; i++)
			{
				int indexA = block.DeleteStartA + i;
				differences.Add(new LineDifference(indexA + 1, null, diff.PiecesOld[indexA], null, LineDifferenceType.Deleted));
			}

			for (int i = pairedCount; i < block.InsertCountB; i++)
			{
				int indexB = block.InsertStartB + i;
				differences.Add(new LineDifference(null, indexB + 1, null, diff.PiecesNew[indexB], LineDifferenceType.Added));
			}
		}

		return new ReadOnlyCollection<LineDifference>(differences);
	}

	/// <summary>
	/// Generates side-by-side diff model
	/// </summary>
	/// <param name="file1">First file path</param>
	/// <param name="file2">Second file path</param>
	/// <returns>Side-by-side diff model</returns>
	public static SideBySideDiffModel GenerateSideBySideDiff(string file1, string file2)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		IFileSystem fileSystem = FileSystemProvider.Current;

		if (!fileSystem.File.Exists(file1) || !fileSystem.File.Exists(file2))
		{
			throw new FileNotFoundException(FilesNotFoundMessage);
		}

		(string content1, string content2) = ReadComparableContent(file1, file2);

		// Lines are compared with whether they are terminated, as in every other diff view
		SideBySideDiffModel model = SideBySideDiffBuilder.Diff(Differ, content1, content2, ignoreWhiteSpace: false, ignoreCase: false, TerminatedLineChunker.Instance, WordChunker.Instance);
		StripTerminators(model.OldText.Lines);
		StripTerminators(model.NewText.Lines);

		return model;
	}

	/// <summary>
	/// Removes the terminator <see cref="TerminatedLineChunker"/> leaves on each line of a diff pane
	/// </summary>
	/// <param name="lines">The lines of the pane</param>
	private static void StripTerminators(List<DiffPiece> lines)
	{
		foreach (DiffPiece line in lines)
		{
			if (line.Text is not null)
			{
				line.Text = StripTerminator(line.Text);
			}

			if (line.SubPieces.Count > 0 && line.SubPieces[^1].Text is { } lastText && lastText.EndsWith('\n'))
			{
				line.SubPieces[^1].Text = StripTerminator(lastText);
			}
		}
	}

	/// <summary>
	/// Generates change summary showing only added/removed lines
	/// </summary>
	/// <param name="file1">First file path</param>
	/// <param name="file2">Second file path</param>
	/// <returns>Collection of colored diff lines with only changes</returns>
	public static Collection<ColoredDiffLine> GenerateChangeSummary(string file1, string file2)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		Collection<ColoredDiffLine> coloredDiff = GenerateColoredDiff(file1, file2);

		// Filter to only show additions, deletions, and headers
		List<ColoredDiffLine> filteredLines = [.. coloredDiff.Where(line => line.Color != DiffColor.Default)];

		Collection<ColoredDiffLine> result = [.. filteredLines];

		return result;
	}
}
