// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Services;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Text;
using DiffPlex.Model;
using ktsu.BlastMerge.Models;

/// <summary>
/// Compares file contents to find differences
/// </summary>
public static class FileDiffer
{
	// Merge conflict marker constants
	private const string ConflictMarkerStart = "<<<<<<< Version 1";
	private const string ConflictMarkerSeparator = "=======";
	private const string ConflictMarkerEnd = ">>>>>>> Version 2";
	private const string ConflictMarkerDeleted = "<<<<<<< Version 1 (deleted)";
	private const string ConflictMarkerDeletedEnd = ">>>>>>> Version 2 (not present)";
	private const string ConflictMarkerAdded = "<<<<<<< Version 1 (not present)";
	private const string ConflictMarkerAddedEnd = ">>>>>>> Version 2 (added)";
	/// <summary>
	/// Groups files by their hash to identify unique versions.
	///
	/// IMPORTANT: This method has been updated to prevent files with different names from being
	/// compared/merged together when using glob patterns. Previously, a glob pattern like "*.config"
	/// could match files such as "app.config", "web.config", and "database.config", and the system
	/// would attempt to merge these unrelated files if they had different content hashes.
	///
	/// The fix ensures that files are first grouped by filename (basename without path), then by
	/// content hash within each filename group. This prevents unrelated files that happen to match
	/// the same glob pattern from being incorrectly grouped for comparison or merging.
	///
	/// Example:
	/// - Before fix: *.config might group app.config, web.config, database.config together for merging
	/// - After fix: Only files with identical names (e.g., multiple app.config files) are considered for merging
	/// </summary>
	/// <param name="filePaths">List of file paths to group</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>A collection of file groups where each group contains identical files</returns>
	public static IReadOnlyCollection<FileGroup> GroupFilesByHash(IReadOnlyCollection<string> filePaths, IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(filePaths);

		// Use the safer grouping method that considers both filename and content
		return GroupFilesByFilenameAndHash(filePaths, fileSystem);
	}

	/// <summary>
	/// Groups files by filename and content hash, as <see cref="GroupFilesByHash(IReadOnlyCollection{string}, IFileSystem?)"/>
	/// does, and records each file that could not be read.
	/// </summary>
	/// <param name="filePaths">List of file paths to group</param>
	/// <param name="fileSystem">File system abstraction (null for the default filesystem)</param>
	/// <param name="failures">Receives each file that could not be read, and was therefore left out of every group.</param>
	/// <returns>A collection of file groups where each group contains identical files</returns>
	public static IReadOnlyCollection<FileGroup> GroupFilesByHash(IReadOnlyCollection<string> filePaths, IFileSystem? fileSystem, ICollection<FileHashFailure> failures)
	{
		Ensure.NotNull(filePaths);
		Ensure.NotNull(failures);

		return GroupFilesByFilenameAndHash(filePaths, fileSystem, failures);
	}

	/// <summary>
	/// Groups files by their filename (without path) first, then by content hash within each filename group.
	/// This prevents files with different names from being compared/merged together.
	/// </summary>
	/// <param name="filePaths">List of file paths to group</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>A collection of file groups where each group contains files with the same name and identical content</returns>
	/// <remarks>
	/// A file that cannot be read, such as a dangling symlink or a file another process has locked, is
	/// left out of every group rather than aborting the whole grouping (ktsu-dev/BlastMerge#98).
	/// </remarks>
	public static IReadOnlyCollection<FileGroup> GroupFilesByFilenameAndHash(IReadOnlyCollection<string> filePaths, IFileSystem? fileSystem = null) =>
		GroupFilesByFilenameAndHash(filePaths, fileSystem, failures: null);

	/// <summary>
	/// Groups files by their filename (without path) first, then by content hash within each filename group,
	/// and records each file that could not be read.
	/// </summary>
	/// <param name="filePaths">List of file paths to group</param>
	/// <param name="fileSystem">File system abstraction (null for the default filesystem)</param>
	/// <param name="failures">Receives each file that could not be read, and was therefore left out of every group.</param>
	/// <returns>A collection of file groups where each group contains files with the same name and identical content</returns>
	public static IReadOnlyCollection<FileGroup> GroupFilesByFilenameAndHash(IReadOnlyCollection<string> filePaths, IFileSystem? fileSystem, ICollection<FileHashFailure>? failures)
	{
		Ensure.NotNull(filePaths);

		// First group by filename (basename without path)
		Dictionary<string, List<string>> filenameGroups = filePaths
			.GroupBy(Path.GetFileName)
			.ToDictionary(g => g.Key!, g => g.ToList());

		// Then group by content hash within each filename group
		List<FileGroup> allGroups = [];

		foreach (List<string> pathsWithSameName in filenameGroups.Values)
		{
			if (pathsWithSameName.Count == 1)
			{
				// Single file with this name - create a group for it
				if (!TryComputeFileHash(pathsWithSameName[0], fileSystem, failures, out string hash))
				{
					continue;
				}

				FileGroup group = new() { Hash = hash };
				group.AddFilePath(pathsWithSameName[0]);
				allGroups.Add(group);
			}
			else
			{
				// Multiple files with same name - group by content hash
				Dictionary<string, FileGroup> hashGroups = [];

				foreach (string filePath in pathsWithSameName)
				{
					if (!TryComputeFileHash(filePath, fileSystem, failures, out string hash))
					{
						continue;
					}

					if (!hashGroups.TryGetValue(hash, out FileGroup? group))
					{
						group = new FileGroup { Hash = hash };
						hashGroups[hash] = group;
					}

					group.AddFilePath(filePath);
				}

				allGroups.AddRange(hashGroups.Values);
			}
		}

		return allGroups.AsReadOnly();
	}

	/// <summary>
	/// Groups files by content hash only (legacy behavior - may group files with different names).
	/// Use GroupFilesByFilenameAndHash for safer grouping that prevents unrelated files from being merged.
	/// </summary>
	/// <param name="filePaths">List of file paths to group</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>A collection of file groups where each group contains identical files (regardless of filename)</returns>
	public static IReadOnlyCollection<FileGroup> GroupFilesByHashOnly(IReadOnlyCollection<string> filePaths, IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(filePaths);

		Dictionary<string, FileGroup> groups = [];

		foreach (string filePath in filePaths)
		{
			if (!TryComputeFileHash(filePath, fileSystem, failures: null, out string hash))
			{
				continue;
			}

			if (!groups.TryGetValue(hash, out FileGroup? group))
			{
				group = new FileGroup { Hash = hash };
				groups[hash] = group;
			}

			group.AddFilePath(filePath);
		}

		return [.. groups.Values];
	}

	/// <summary>
	/// Hashes a file, or records why it could not be read, the way the batch path's hashing phase does.
	/// </summary>
	/// <param name="filePath">The file to hash.</param>
	/// <param name="fileSystem">File system abstraction (null for the default filesystem).</param>
	/// <param name="failures">Receives the file if it cannot be read; may be null.</param>
	/// <param name="hash">The file's hash, or an empty string if it could not be read.</param>
	/// <returns>True if the file was hashed; false if it could not be read.</returns>
	private static bool TryComputeFileHash(string filePath, IFileSystem? fileSystem, ICollection<FileHashFailure>? failures, out string hash)
	{
		try
		{
			hash = FileHasher.ComputeFileHash(filePath, fileSystem);
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			failures?.Add(new FileHashFailure(filePath, ex.Message));
			hash = string.Empty;
			return false;
		}
	}

	/// <summary>
	/// Finds differences between two files using DiffPlex
	/// </summary>
	/// <param name="file1">First file path</param>
	/// <param name="file2">Second file path</param>
	/// <returns>Collection of line differences</returns>
	public static IReadOnlyCollection<LineDifference> FindDifferences(string file1, string file2) =>
		// Use DiffPlex implementation for better performance and accuracy
		DiffPlexDiffer.FindDifferences(file1, file2);

	/// <summary>
	/// Compares two directories and finds differences between files
	/// </summary>
	/// <param name="dir1">Path to the first directory</param>
	/// <param name="dir2">Path to the second directory</param>
	/// <param name="searchPattern">File search pattern (e.g., "*.txt")</param>
	/// <param name="recursive">Whether to search subdirectories recursively</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>A DirectoryComparisonResult containing the comparison results</returns>
	public static DirectoryComparisonResult FindDifferences(string dir1, string dir2, string searchPattern, bool recursive = false, IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(dir1);
		Ensure.NotNull(dir2);
		Ensure.NotNull(searchPattern);

		fileSystem ??= new FileSystem();

		// Get all files from both directories
		HashSet<string> files1 = fileSystem.Directory.Exists(dir1)
			? [.. EnumerateComparableFiles(dir1, searchPattern, recursive, fileSystem).Select(f => fileSystem.Path.GetRelativePath(dir1, f))]
			: [];

		HashSet<string> files2 = fileSystem.Directory.Exists(dir2)
			? [.. EnumerateComparableFiles(dir2, searchPattern, recursive, fileSystem).Select(f => fileSystem.Path.GetRelativePath(dir2, f))]
			: [];

		List<string> sameFiles = [];
		List<string> modifiedFiles = [];
		List<string> onlyInDir1 = [];
		List<string> onlyInDir2 = [];

		// Find files that exist in both directories
		List<string> commonFiles = [.. files1.Intersect(files2)];

		foreach (string? relativePath in commonFiles)
		{
			string file1Path = Path.Combine(dir1, relativePath);
			string file2Path = Path.Combine(dir2, relativePath);

			try
			{
				// Use DiffPlex for better file comparison
				if (DiffPlexDiffer.AreFilesIdentical(file1Path, file2Path, fileSystem))
				{
					sameFiles.Add(relativePath);
				}
				else
				{
					modifiedFiles.Add(relativePath);
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// If we can't read the files, consider them modified
				modifiedFiles.Add(relativePath);
			}
		}

		// Find files that exist only in dir1
		onlyInDir1.AddRange(files1.Except(files2));

		// Find files that exist only in dir2
		onlyInDir2.AddRange(files2.Except(files1));

		return new DirectoryComparisonResult
		{
			SameFiles = sameFiles.AsReadOnly(),
			ModifiedFiles = modifiedFiles.AsReadOnly(),
			OnlyInDir1 = onlyInDir1.AsReadOnly(),
			OnlyInDir2 = onlyInDir2.AsReadOnly()
		};
	}

	/// <summary>
	/// Lists the files in a directory that match a pattern. A recursive walk never enters version
	/// control metadata directories such as <c>.git</c>, so a repository's objects, refs and
	/// config are not compared as content.
	/// </summary>
	/// <remarks>
	/// The walk never follows a directory link (a symlink or a junction), as <see cref="FileFinder"/>
	/// doesn't: a link back up the tree listed every file again under each path through the cycle as
	/// "only in" one side, and a link to <c>.</c> or <c>..</c> never finished (#120). A subdirectory
	/// that can't be listed is left out rather than ending the whole compare.
	/// </remarks>
	/// <param name="directory">The directory to list</param>
	/// <param name="searchPattern">File search pattern</param>
	/// <param name="recursive">Whether to search subdirectories recursively</param>
	/// <param name="fileSystem">File system abstraction</param>
	/// <returns>The full paths of the matching files</returns>
	private static IEnumerable<string> EnumerateComparableFiles(string directory, string searchPattern, bool recursive, IFileSystem fileSystem)
	{
		Stack<string> pending = new([directory]);
		while (pending.Count > 0)
		{
			string current = pending.Pop();
			string[] files;
			string[] subdirectories;
			try
			{
				files = fileSystem.Directory.GetFiles(current, searchPattern, SearchOption.TopDirectoryOnly);
				subdirectories = recursive ? fileSystem.Directory.GetDirectories(current) : [];
			}
			catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException)
			{
				// The root itself is still listed, so an unreadable root fails as before
				if (current == directory)
				{
					throw;
				}

				continue;
			}

			foreach (string file in files)
			{
				yield return file;
			}

			foreach (string subdirectory in subdirectories.Where(d => !FileFinder.IsVersionControlMetadata(d) && !IsDirectoryLink(d, fileSystem)))
			{
				pending.Push(subdirectory);
			}
		}
	}

	/// <summary>
	/// Whether a directory is a link, a symlink or a junction. On net9.0 and net10.0 both report a
	/// <c>LinkTarget</c>; a reparse point without one, such as a OneDrive folder, is a real folder.
	/// </summary>
	/// <param name="directoryPath">The directory to check</param>
	/// <param name="fileSystem">File system abstraction</param>
	/// <returns>True if the directory is a link; false if it is not, or its link state can't be read</returns>
	private static bool IsDirectoryLink(string directoryPath, IFileSystem fileSystem)
	{
		try
		{
			return fileSystem.DirectoryInfo.New(directoryPath).LinkTarget is not null;
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException
								or DirectoryNotFoundException
								or IOException
								or ArgumentException
								or NotSupportedException)
		{
			return false;
		}
	}

	/// <summary>
	/// Generates a git-style diff between two files
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <returns>A string containing the git-style diff</returns>
	public static string GenerateGitStyleDiff(string file1, string file2) => GenerateGitStyleDiff(file1, file2, false);

	/// <summary>
	/// Generates a git-style diff between two files with optional color
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <param name="useColor">Whether to add color codes to the output</param>
	/// <returns>A string containing the git-style diff</returns>
	public static string GenerateGitStyleDiff(string file1, string file2, bool useColor)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		// Use DiffPlex for git-style diff generation
		string gitDiff = DiffPlexDiffer.GenerateUnifiedDiff(file1, file2);

		if (!useColor || string.IsNullOrEmpty(gitDiff))
		{
			return gitDiff;
		}

		// Add color escape sequences for terminal if requested
		Collection<ColoredDiffLine> coloredDiff = DiffPlexDiffer.GenerateColoredDiff(file1, file2);
		StringBuilder sb = new();

		foreach (ColoredDiffLine line in coloredDiff)
		{
			// Add color escape sequences for terminal
			string coloredLine = line.Color switch
			{
				DiffColor.Addition => $"\u001b[32m{line.Content}\u001b[0m", // Green
				DiffColor.Deletion => $"\u001b[31m{line.Content}\u001b[0m", // Red
				DiffColor.ChunkHeader => $"\u001b[36m{line.Content}\u001b[0m", // Cyan
				DiffColor.FileHeader => $"\u001b[1;34m{line.Content}\u001b[0m", // Bold blue
				DiffColor.Default => line.Content,
				_ => line.Content
			};
			sb.AppendLine(coloredLine);
		}

		return sb.ToString();
	}

	/// <summary>
	/// Generates a colored diff output between two files
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <param name="lines1">Contents of the first file (unused - kept for API compatibility)</param>
	/// <param name="lines2">Contents of the second file (unused - kept for API compatibility)</param>
	/// <returns>List of colored diff lines</returns>
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "Maintaining API compatibility")]
	public static Collection<ColoredDiffLine> GenerateColoredDiff(string file1, string file2, string[] lines1, string[] lines2)
	{
		// Use DiffPlex implementation
		Collection<ColoredDiffLine> diffLines = DiffPlexDiffer.GenerateColoredDiff(file1, file2);
		Collection<ColoredDiffLine> result = [.. diffLines];
		return result;
	}

	/// <summary>
	/// Generates a change summary diff showing only lines added or removed between versions
	/// </summary>
	/// <param name="file1">Path to the first file (version 1)</param>
	/// <param name="file2">Path to the second file (version X)</param>
	/// <param name="useColor">Whether to add color codes to the output</param>
	/// <returns>A string containing the summarized changes</returns>
	public static string GenerateChangeSummaryDiff(string file1, string file2, bool useColor = false)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		IReadOnlyCollection<LineDifference> differences = FindDifferences(file1, file2);
		StringBuilder sb = new();

		BuildChangeSummaryHeader(sb, file1, file2);
		BuildStatisticsSummary(sb, differences);

		if (HasNoDifferences(differences))
		{
			sb.AppendLine("No differences found.");
			return sb.ToString();
		}

		sb.AppendLine();
		BuildDetailedChanges(sb, differences, useColor);

		return sb.ToString();
	}

	/// <summary>
	/// Builds the header section of the change summary.
	/// </summary>
	/// <param name="sb">StringBuilder to append to.</param>
	/// <param name="file1">Path to the first file.</param>
	/// <param name="file2">Path to the second file.</param>
	private static void BuildChangeSummaryHeader(StringBuilder sb, string file1, string file2)
	{
		sb.AppendLine($"Change Summary: {Path.GetFileName(file1)} vs {Path.GetFileName(file2)}");
		sb.AppendLine("----------------------------------------");
	}

	/// <summary>
	/// Builds the statistics summary section.
	/// </summary>
	/// <param name="sb">StringBuilder to append to.</param>
	/// <param name="differences">Collection of line differences.</param>
	private static void BuildStatisticsSummary(StringBuilder sb, IReadOnlyCollection<LineDifference> differences)
	{
		DiffStatistics stats = CountDifferenceTypes(differences);

		if (stats.Modifications > 0)
		{
			sb.AppendLine($"{stats.Modifications} line(s) modified");
		}

		if (stats.Additions > 0)
		{
			sb.AppendLine($"{stats.Additions} line(s) added");
		}

		if (stats.Deletions > 0)
		{
			sb.AppendLine($"{stats.Deletions} line(s) deleted");
		}
	}

	/// <summary>
	/// Counts the different types of changes in the differences.
	/// </summary>
	/// <param name="differences">Collection of line differences.</param>
	/// <returns>Diff statistics with modification, addition, and deletion counts.</returns>
	private static DiffStatistics CountDifferenceTypes(IReadOnlyCollection<LineDifference> differences)
	{
		int modifications = differences.Count(d => d.LineNumber1.HasValue && d.LineNumber2.HasValue);
		int additions = differences.Count(d => !d.LineNumber1.HasValue && d.LineNumber2.HasValue);
		int deletions = differences.Count(d => d.LineNumber1.HasValue && !d.LineNumber2.HasValue);

		return new DiffStatistics
		{
			Modifications = modifications,
			Additions = additions,
			Deletions = deletions
		};
	}

	/// <summary>
	/// Checks if there are no differences found.
	/// </summary>
	/// <param name="differences">Collection of line differences.</param>
	/// <returns>True if no differences exist.</returns>
	private static bool HasNoDifferences(IReadOnlyCollection<LineDifference> differences)
	{
		DiffStatistics stats = CountDifferenceTypes(differences);
		return !stats.HasDifferences;
	}

	/// <summary>
	/// Builds the detailed changes section.
	/// </summary>
	/// <param name="sb">StringBuilder to append to.</param>
	/// <param name="differences">Collection of line differences.</param>
	/// <param name="useColor">Whether to use color codes.</param>
	private static void BuildDetailedChanges(StringBuilder sb, IReadOnlyCollection<LineDifference> differences, bool useColor)
	{
		foreach (LineDifference diff in differences)
		{
			string diffLine = FormatDifferenceDetail(diff, useColor);
			if (diffLine.Length > 0)
			{
				sb.AppendLine(diffLine);
			}
		}
	}

	/// <summary>
	/// Formats a single difference for detailed display.
	/// </summary>
	/// <param name="diff">The line difference to format.</param>
	/// <param name="useColor">Whether to use color codes.</param>
	/// <returns>Formatted difference string.</returns>
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3358:Ternary operators should not be nested", Justification = "<Pending>")]
	private static string FormatDifferenceDetail(LineDifference diff, bool useColor)
	{
		return diff.LineNumber1.HasValue && diff.LineNumber2.HasValue
			? FormatModifiedLine(diff, useColor)
			: !diff.LineNumber1.HasValue && diff.LineNumber2.HasValue
			? FormatAddedLine(diff, useColor)
			: diff.LineNumber1.HasValue && !diff.LineNumber2.HasValue
			? FormatDeletedLine(diff, useColor)
			: string.Empty;
	}

	/// <summary>
	/// Formats a modified line with optional color.
	/// </summary>
	/// <param name="diff">The line difference.</param>
	/// <param name="useColor">Whether to use color codes.</param>
	/// <returns>Formatted modified line string.</returns>
	private static string FormatModifiedLine(LineDifference diff, bool useColor)
	{
		ColorCodePair colors = GetColorCodes(useColor, "\u001b[33m"); // Yellow for modified
		return $"{colors.Prefix}Modified line {diff.LineNumber1}: {diff.Content1} → {diff.Content2}{colors.Suffix}";
	}

	/// <summary>
	/// Formats an added line with optional color.
	/// </summary>
	/// <param name="diff">The line difference.</param>
	/// <param name="useColor">Whether to use color codes.</param>
	/// <returns>Formatted added line string.</returns>
	private static string FormatAddedLine(LineDifference diff, bool useColor)
	{
		ColorCodePair colors = GetColorCodes(useColor, "\u001b[32m"); // Green for added
		return $"{colors.Prefix}Added line {diff.LineNumber2}: {diff.Content2}{colors.Suffix}";
	}

	/// <summary>
	/// Formats a deleted line with optional color.
	/// </summary>
	/// <param name="diff">The line difference.</param>
	/// <param name="useColor">Whether to use color codes.</param>
	/// <returns>Formatted deleted line string.</returns>
	private static string FormatDeletedLine(LineDifference diff, bool useColor)
	{
		ColorCodePair colors = GetColorCodes(useColor, "\u001b[31m"); // Red for deleted
		return $"{colors.Prefix}Deleted line {diff.LineNumber1}: {diff.Content1}{colors.Suffix}";
	}

	/// <summary>
	/// Gets color codes for formatting.
	/// </summary>
	/// <param name="useColor">Whether to use color codes.</param>
	/// <param name="colorCode">The ANSI color code to use.</param>
	/// <returns>Color code pair with prefix and suffix codes.</returns>
	private static ColorCodePair GetColorCodes(bool useColor, string colorCode) =>
		useColor ? ColorCodePair.CreateAnsi(colorCode) : ColorCodePair.None;

	/// <summary>
	/// Generates a colored change summary showing added and removed lines. A modified line is
	/// listed as its old content removed and its new content added.
	/// </summary>
	/// <param name="file1">Path to the first file (version 1)</param>
	/// <param name="file2">Path to the second file (version X)</param>
	/// <returns>List of colored diff lines showing only changes</returns>
	public static Collection<ColoredDiffLine> GenerateColoredChangeSummary(string file1, string file2)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		Collection<ColoredDiffLine> result =
		[
			// Add header
			new($"Change Summary: {Path.GetFileName(file1)} vs {Path.GetFileName(file2)}", DiffColor.FileHeader),
			new("----------------------------------------", DiffColor.Default)
		];

		// Use DiffPlex to get differences
		IReadOnlyCollection<LineDifference> differences = FindDifferences(file1, file2);

		// Track added and removed lines
		List<(int, string)> addedLines = [];
		List<(int, string)> removedLines = [];

		// A modified line has both line numbers set, so it is listed in both sections:
		// its old content as removed and its new content as added.
		foreach (LineDifference diff in differences)
		{
			if (diff.LineNumber1.HasValue)
			{
				removedLines.Add((diff.LineNumber1.Value, diff.Content1 ?? ""));
			}

			if (diff.LineNumber2.HasValue)
			{
				addedLines.Add((diff.LineNumber2.Value, diff.Content2 ?? ""));
			}
		}

		// Output removed lines (in version 1 but not in version X)
		if (removedLines.Count > 0)
		{
			result.Add(new ColoredDiffLine("REMOVED LINES (in version 1 but not in version X):", DiffColor.ChunkHeader));

			foreach ((int lineNum, string content) in removedLines)
			{
				result.Add(new ColoredDiffLine($"- Line {lineNum}: {content}", DiffColor.Deletion));
			}

			result.Add(new ColoredDiffLine("", DiffColor.Default));
		}

		// Output added lines (in version X but not in version 1)
		if (addedLines.Count > 0)
		{
			result.Add(new ColoredDiffLine("ADDED LINES (in version X but not in version 1):", DiffColor.ChunkHeader));

			foreach ((int lineNum, string content) in addedLines)
			{
				result.Add(new ColoredDiffLine($"+ Line {lineNum}: {content}", DiffColor.Addition));
			}
		}

		return result;
	}

	/// <summary>
	/// Copies the content from source file to target file
	/// </summary>
	/// <param name="sourceFile">Path to the source file</param>
	/// <param name="targetFile">Path to the target file</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	public static void SyncFile(string sourceFile, string targetFile, IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(sourceFile);
		Ensure.NotNull(targetFile);

		fileSystem ??= new FileSystem();

		string? targetDir = fileSystem.Path.GetDirectoryName(targetFile);
		if (!string.IsNullOrEmpty(targetDir))
		{
			fileSystem.Directory.CreateDirectory(targetDir);
		}

		fileSystem.File.Copy(sourceFile, targetFile, overwrite: true);
	}

	/// <summary>
	/// Calculates similarity score between two files based on line matching
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>
	/// A similarity score between 0.0 (completely different) and 1.0 (identical). Binary content
	/// scores 1.0 or 0.0 and nothing in between, because it is never decoded into lines to compare.
	/// </returns>
	public static double CalculateFileSimilarity(string file1, string file2, IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		fileSystem ??= new FileSystem();

		// Binary content has no lines to compare; reading it as text would decode bytes this method
		// cannot put back. Report it the way git does, identical or not, with no line-level detail.
		if (BinaryContentDetector.IsBinaryFile(file1, fileSystem) || BinaryContentDetector.IsBinaryFile(file2, fileSystem))
		{
			return AreFilesByteIdentical(file1, file2, fileSystem) ? 1.0 : 0.0;
		}

		string[] lines1 = fileSystem.File.ReadAllLines(file1);
		string[] lines2 = fileSystem.File.ReadAllLines(file2);

		return CalculateLineSimilarity(lines1, lines2);
	}

	/// <summary>
	/// Calculates similarity score between two sets of lines
	/// </summary>
	/// <param name="lines1">Lines from the first file</param>
	/// <param name="lines2">Lines from the second file</param>
	/// <returns>A similarity score between 0.0 (completely different) and 1.0 (identical)</returns>
	/// <remarks>
	/// Lines are compared as a multiset, not a set: a line present three times on one side and once
	/// on the other counts as one match and two mismatches. Comparing the distinct values alone
	/// scored such a pair 1.0 — identical — because both sides held the same set, which let a
	/// genuinely divergent file win <see cref="FindMostSimilarFiles"/>
	/// and be merged first. Where neither side repeats a line the multiset is the set, so those
	/// scores are unchanged. Line order is still not considered.
	/// </remarks>
	public static double CalculateLineSimilarity(string[] lines1, string[] lines2)
	{
		Ensure.NotNull(lines1);
		Ensure.NotNull(lines2);

		if (lines1.Length == 0 && lines2.Length == 0)
		{
			return 1.0; // Both empty, completely similar
		}

		if (lines1.Length == 0 || lines2.Length == 0)
		{
			return 0.0; // One empty, completely different
		}

		// Calculate similarity without using temporary files
		// Use direct string comparison to avoid file system dependencies
		string content1 = string.Join("\n", lines1);
		string content2 = string.Join("\n", lines2);

		if (content1 == content2)
		{
			return 1.0; // Identical content
		}

		Dictionary<string, int> lines1Counts = CountOccurrences(lines1);
		Dictionary<string, int> lines2Counts = CountOccurrences(lines2);

		// A repeated line matches only as many times as the scarcer side can supply, and a line the other
		// side does not have at all contributes nothing.
		int commonLines = lines1Counts.Sum(entry =>
			lines2Counts.TryGetValue(entry.Key, out int countIn2) ? Math.Min(entry.Value, countIn2) : 0);

		// The multiset union: every line from both sides, with the matched ones counted once.
		// Both lengths are non-zero here, so this is at least 1 and the division is safe.
		int totalLines = lines1.Length + lines2.Length - commonLines;

		// Calculate similarity as ratio of common lines to total lines
		return (double)commonLines / totalLines;
	}

	/// <summary>
	/// Counts how many times each distinct line appears.
	/// </summary>
	/// <param name="lines">The lines to count</param>
	/// <returns>A map from each distinct line to the number of times it occurs in <paramref name="lines"/></returns>
	private static Dictionary<string, int> CountOccurrences(string[] lines)
	{
		Dictionary<string, int> counts = new(lines.Length, StringComparer.Ordinal);
		foreach (string line in lines)
		{
			counts.TryGetValue(line, out int count);
			counts[line] = count + 1;
		}

		return counts;
	}

	/// <summary>
	/// Compares two files byte for byte, via their content hashes.
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <param name="fileSystem">File system abstraction</param>
	/// <returns>True if both files hold exactly the same bytes</returns>
	private static bool AreFilesByteIdentical(string file1, string file2, IFileSystem fileSystem) =>
		string.Equals(
			FileHasher.ComputeFileHash(file1, fileSystem),
			FileHasher.ComputeFileHash(file2, fileSystem),
			StringComparison.Ordinal);

	/// <summary>
	/// Calculates a hash for string content
	/// </summary>
	/// <param name="content">The string content to hash</param>
	/// <returns>The hash as a hex string</returns>
	public static string CalculateFileHash(string content) => FileHasher.ComputeContentHash(content);

	/// <summary>
	/// Finds the two most similar files from a collection of unique file groups.
	/// Only compares files with the same filename to prevent merging unrelated files.
	/// </summary>
	/// <param name="fileGroups">Collection of file groups with different content</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>
	/// A FileSimilarity object with the most similar pair, or null if less than 2 groups, or if no
	/// two groups may be merged. Pairs where either side holds binary content are never offered:
	/// merging them as text would rewrite their bytes through a UTF-8 round trip that cannot
	/// represent them.
	/// </returns>
	public static FileSimilarity? FindMostSimilarFiles(IReadOnlyCollection<FileGroup> fileGroups, IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(fileGroups);

		if (fileGroups.Count < 2)
		{
			return null;
		}

		List<FileGroup> groups = [.. fileGroups];
		FileSimilarity? mostSimilar = null;
		double highestSimilarity = -1.0;

		var comparisons = groups.SelectMany((group1, i) =>
			groups.Skip(i + 1).Select(group2 => new { group1, group2 }))
			.Where(pair =>
			{
				string file1 = pair.group1.FilePaths.First();
				string file2 = pair.group2.FilePaths.First();
				string filename1 = Path.GetFileName(file1);
				string filename2 = Path.GetFileName(file2);
				// Binary content is left out of the choice entirely: the merge that follows this
				// selection reads both sides as text and writes the result back, which would
				// replace every byte that is not valid UTF-8.
				return string.Equals(filename1, filename2, StringComparison.OrdinalIgnoreCase)
					&& !BinaryContentDetector.IsBinaryFileContent(file1, fileSystem)
					&& !BinaryContentDetector.IsBinaryFileContent(file2, fileSystem);
			})
			.Select(pair =>
			{
				string file1 = pair.group1.FilePaths.First();
				string file2 = pair.group2.FilePaths.First();
				double similarity = CalculateFileSimilarity(file1, file2, fileSystem);
				return new { file1, file2, similarity };
			});

		var bestMatch = comparisons.Where(c => c.similarity > highestSimilarity)
			.OrderByDescending(c => c.similarity)
			.FirstOrDefault();

		if (bestMatch != null)
		{
			mostSimilar = new FileSimilarity(bestMatch.file1, bestMatch.file2, bestMatch.similarity);
		}

		return mostSimilar;
	}

	/// <summary>
	/// Performs a three-way merge between two files, detecting conflicts
	/// </summary>
	/// <param name="file1">Path to the first file</param>
	/// <param name="file2">Path to the second file</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>A MergeResult containing the merged content and any conflicts</returns>
	/// <exception cref="BinaryContentException">Thrown when either file holds binary content.</exception>
	public static MergeResult MergeFiles(string file1, string file2, IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);

		fileSystem ??= new FileSystem();

		// Refuse before reading anything: a text merge of binary content writes a UTF-8 transcription
		// of the file back over the original, and the bytes it could not represent are gone by then.
		// The whole file is checked, because an invalid byte past the sample would be lost the same way.
		if (BinaryContentDetector.IsBinaryFileContent(file1, fileSystem) || BinaryContentDetector.IsBinaryFileContent(file2, fileSystem))
		{
			throw BinaryContentException.ForFiles(file1, file2);
		}

		// Read the raw text rather than ReadAllLines so the sources' line-ending style survives to
		// the merge result; ReadAllLines discards it and leaves every write site guessing.
		string content1 = fileSystem.File.ReadAllText(file1);
		string content2 = fileSystem.File.ReadAllText(file2);

		string[] lines1 = LineEndingDetector.SplitLines(content1);
		string[] lines2 = LineEndingDetector.SplitLines(content2);

		return MergeLines(lines1, lines2, LineEndingDetector.Detect(content1, content2)) with
		{
			EndsWithLineEnding = LineEndingDetector.EndsWithLineEnding(content1, content2),
			HasUtf8Bom = Utf8BomDetector.HasUtf8Bom(file1, file2, fileSystem),
		};
	}

	/// <summary>
	/// Performs a merge between two sets of lines, detecting conflicts
	/// </summary>
	/// <param name="lines1">Lines from the first file</param>
	/// <param name="lines2">Lines from the second file</param>
	/// <param name="lineEnding">
	/// The line ending the merged content should be written with. Defaults to
	/// <see cref="Environment.NewLine"/>, because lines alone no longer carry the style their file
	/// used; callers that still have the raw content should pass the detected style instead.
	/// </param>
	/// <returns>A MergeResult containing the merged content and any conflicts</returns>
	public static MergeResult MergeLines(string[] lines1, string[] lines2, string? lineEnding = null)
	{
		Ensure.NotNull(lines1);
		Ensure.NotNull(lines2);

		// Walk DiffPlex's diff blocks directly. Each block carries the exact position and
		// length of the change on both sides, so unchanged lines can be emitted up to the
		// block regardless of whether it is a modification, a pure insertion, or a pure
		// deletion. Replaying per-line differences instead loses that position information
		// for one-sided changes, which drops and duplicates lines.
		DiffResult diffResult = DiffPlexHelper.CreateLineDiffsFromLines(lines1, lines2);

		List<string> mergedLines = [];
		List<MergeConflict> conflicts = [];
		int position1 = 0;

		foreach (DiffPlex.Model.DiffBlock block in diffResult.DiffBlocks)
		{
			AddUnchangedLinesBeforeBlock(lines1, mergedLines, position1, block);
			AddConflictForBlock(lines1, lines2, block, mergedLines, conflicts);
			position1 = block.DeleteStartA + block.DeleteCountA;
		}

		AddRemainingUnchangedLines(lines1, mergedLines, position1);

		return new MergeResult(mergedLines.AsReadOnly(), conflicts.AsReadOnly(), lineEnding ?? Environment.NewLine);
	}

	/// <summary>
	/// Emits the unchanged lines that sit between the previous diff block and this one.
	/// </summary>
	/// <param name="lines1">Lines from the first file</param>
	/// <param name="mergedLines">The merged output being built</param>
	/// <param name="position1">Current read position in <paramref name="lines1"/></param>
	/// <param name="block">The diff block about to be processed</param>
	private static void AddUnchangedLinesBeforeBlock(string[] lines1, List<string> mergedLines, int position1, DiffPlex.Model.DiffBlock block)
	{
		// Unchanged content is identical on both sides, so it can be taken from either file.
		for (int i = position1; i < block.DeleteStartA && i < lines1.Length; i++)
		{
			mergedLines.Add(lines1[i]);
		}
	}

	/// <summary>
	/// Emits the conflict markers for a single diff block.
	/// </summary>
	/// <param name="lines1">Lines from the first file</param>
	/// <param name="lines2">Lines from the second file</param>
	/// <param name="block">The diff block to emit</param>
	/// <param name="mergedLines">The merged output being built</param>
	/// <param name="conflicts">The conflicts collected so far</param>
	private static void AddConflictForBlock(string[] lines1, string[] lines2, DiffPlex.Model.DiffBlock block, List<string> mergedLines, List<MergeConflict> conflicts)
	{
		string[] deleted = DiffPlexHelper.GetLinesInRange(lines1, block.DeleteStartA, block.DeleteStartA + block.DeleteCountA);
		string[] inserted = DiffPlexHelper.GetLinesInRange(lines2, block.InsertStartB, block.InsertStartB + block.InsertCountB);

		if (deleted.Length > 0 && inserted.Length > 0)
		{
			AddConflictBlock(mergedLines, conflicts, ConflictMarkerStart, ConflictMarkerEnd, deleted, inserted);
		}
		else if (deleted.Length > 0)
		{
			AddConflictBlock(mergedLines, conflicts, ConflictMarkerDeleted, ConflictMarkerDeletedEnd, deleted, inserted);
		}
		else if (inserted.Length > 0)
		{
			AddConflictBlock(mergedLines, conflicts, ConflictMarkerAdded, ConflictMarkerAddedEnd, deleted, inserted);
		}
	}

	/// <summary>
	/// Writes one conflict block to the output and records the matching <see cref="MergeConflict"/>.
	/// </summary>
	/// <param name="mergedLines">The merged output being built</param>
	/// <param name="conflicts">The conflicts collected so far</param>
	/// <param name="startMarker">Marker opening the block</param>
	/// <param name="endMarker">Marker closing the block</param>
	/// <param name="deleted">Lines contributed by the first file, which may be empty</param>
	/// <param name="inserted">Lines contributed by the second file, which may be empty</param>
	private static void AddConflictBlock(List<string> mergedLines, List<MergeConflict> conflicts, string startMarker, string endMarker, string[] deleted, string[] inserted)
	{
		// A block can span several lines, so each side is recorded as a single newline-joined
		// value; a side that contributes nothing is recorded as null.
		string? content1 = deleted.Length > 0 ? string.Join(Environment.NewLine, deleted) : null;
		string? content2 = inserted.Length > 0 ? string.Join(Environment.NewLine, inserted) : null;

		conflicts.Add(new MergeConflict(mergedLines.Count + 1, content1, content2, null, false));

		mergedLines.Add(startMarker);
		mergedLines.AddRange(deleted);
		mergedLines.Add(ConflictMarkerSeparator);
		mergedLines.AddRange(inserted);
		mergedLines.Add(endMarker);
	}

	/// <summary>
	/// Emits the unchanged lines that follow the last diff block.
	/// </summary>
	/// <param name="lines1">Lines from the first file</param>
	/// <param name="mergedLines">The merged output being built</param>
	/// <param name="position1">Current read position in <paramref name="lines1"/></param>
	private static void AddRemainingUnchangedLines(string[] lines1, List<string> mergedLines, int position1)
	{
		for (int i = position1; i < lines1.Length; i++)
		{
			mergedLines.Add(lines1[i]);
		}
	}
}

