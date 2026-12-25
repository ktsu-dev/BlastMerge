// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Services;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using ktsu.BlastMerge.Models;

/// <summary>
/// Orchestrates iterative merge processes for multiple file versions
/// </summary>
public static class IterativeMergeOrchestrator
{
	/// <summary>
	/// Starts an iterative merge process for multiple file versions
	/// </summary>
	/// <param name="fileGroups">The unique file groups to merge</param>
	/// <param name="mergeCallback">Callback function to perform individual merges</param>
	/// <param name="statusCallback">Callback function to report merge status</param>
	/// <param name="continuationCallback">Callback function to ask whether to continue</param>
	/// <param name="fileSystem">File system abstraction (optional)</param>
	/// <returns>The completion result of the merge process</returns>
	public static MergeCompletionResult StartIterativeMergeProcess(
		IReadOnlyCollection<FileGroup> fileGroups,
		Func<string, string, string?, MergeResult?> mergeCallback,
		Action<MergeSessionStatus> statusCallback,
		Func<bool> continuationCallback,
		IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(fileGroups);
		Ensure.NotNull(mergeCallback);
		Ensure.NotNull(statusCallback);
		Ensure.NotNull(continuationCallback);

		// Use provided fileSystem or get the default one
		fileSystem ??= FileSystemProvider.Current;

		// Create a working copy of file groups that we'll update as we merge
		List<FileGroup> remainingGroups = [.. fileGroups];
		List<MergeOperationSummary> operations = [];
		int initialFileGroups = fileGroups.Count;
		int totalFilesMerged = fileGroups.Sum(g => g.FilePaths.Count);
		int mergeCount = 1;

		while (remainingGroups.Count > 1)
		{
			// Find the two most similar groups among remaining groups
			FileSimilarity? similarity = FileDiffer.FindMostSimilarFiles(remainingGroups, fileSystem);

			if (similarity == null)
			{
				// No mergeable pair found - this happens when the remaining files have different names,
				// or when their content is binary, and our safety checks prevent merging either way.
				// This is the intended safe behavior, not an error. Merges already done before reaching this
				// point were written to disk and are in the Operations table, so they are counted and reported.
				int mergesDone = mergeCount - 1;

				// The versions that are binary or not valid UTF-8 are reported, so a caller can say they still
				// differ rather than report them as merged (ktsu-dev/BlastMerge#104)
				List<FileGroup> binaryGroups = [.. remainingGroups.Where(group =>
					group.FilePaths.Count > 0 && BinaryContentDetector.IsBinaryFileContent(group.FilePaths.First(), fileSystem))];

				return new MergeCompletionResult(true, null, 0, NoMergeablePairMessage(mergesDone))
				{
					TotalMergeOperations = mergesDone,
					InitialFileGroups = initialFileGroups,
					TotalFilesMerged = totalFilesMerged,
					Operations = operations.AsReadOnly(),
					UnmergedBinaryVersions = binaryGroups.Count,
					UnmergedBinaryFiles = [.. binaryGroups.SelectMany(group => group.FilePaths)]
				};
			}

			// Perform the merge
			MergeResult? mergeResult = mergeCallback(similarity.FilePath1, similarity.FilePath2, null);

			// Report status to UI (after merge UI)
			MergeSessionStatus status = new(mergeCount, remainingGroups.Sum(g => g.FilePaths.Count), mergeCount - 1, similarity);
			statusCallback(status);

			if (mergeResult == null)
			{
				return new MergeCompletionResult(false, null, 0, "cancelled")
				{
					TotalMergeOperations = mergeCount - 1,
					InitialFileGroups = initialFileGroups,
					TotalFilesMerged = totalFilesMerged,
					Operations = operations.AsReadOnly()
				};
			}

			// Update all files with the merged result, in the line-ending style the merge detected
			// from its sources rather than whichever style this host happens to use.
			string mergedContent = mergeResult.ToContent();

			try
			{
				// Find the groups being merged
				FileGroup group1 = remainingGroups.First(g => g.FilePaths.Contains(similarity.FilePath1));
				FileGroup group2 = remainingGroups.First(g => g.FilePaths.Contains(similarity.FilePath2));

				// Create a new merged group with all files from both groups
				FileGroup mergedGroup = new([.. group1.FilePaths, .. group2.FilePaths])
				{
					Hash = FileDiffer.CalculateFileHash(mergedContent)
				};

				// Track this operation
				MergeOperationSummary operation = new()
				{
					OperationNumber = mergeCount,
					FilePath1 = similarity.FilePath1,
					FilePath2 = similarity.FilePath2,
					SimilarityScore = similarity.SimilarityScore,
					FilesAffected = group1.FilePaths.Count + group2.FilePaths.Count,
					ConflictsResolved = mergeResult.Conflicts.Count,
					MergedLineCount = mergeResult.MergedLines.Count
				};
				operations.Add(operation);

				// Update all files in both groups with the merged content, or none of them if one can't be written
				MergedContentWriter.WriteToAll(fileSystem, mergedGroup.FilePaths, mergedContent, mergeResult.ContentEncoding);

				// Remove the original groups and add the merged group
				remainingGroups.Remove(group1);
				remainingGroups.Remove(group2);
				remainingGroups.Add(mergedGroup);
			}
			catch (IOException ex)
			{
				return new MergeCompletionResult(false, mergedContent, LineEndingDetector.SplitLines(mergedContent).Length, $"error: {ex.Message}")
				{
					// The failed operation is in the Operations table, so it counts as one that was attempted.
					TotalMergeOperations = operations.Count,
					InitialFileGroups = initialFileGroups,
					TotalFilesMerged = totalFilesMerged,
					Operations = operations.AsReadOnly()
				};
			}
			catch (UnauthorizedAccessException ex)
			{
				return new MergeCompletionResult(false, mergedContent, LineEndingDetector.SplitLines(mergedContent).Length, $"access denied: {ex.Message}")
				{
					TotalMergeOperations = operations.Count,
					InitialFileGroups = initialFileGroups,
					TotalFilesMerged = totalFilesMerged,
					Operations = operations.AsReadOnly()
				};
			}

			mergeCount++;

			// Check if user wants to continue (if there are more groups to merge)
			if (remainingGroups.Count > 1 && !continuationCallback())
			{
				return new MergeCompletionResult(false, mergedContent, LineEndingDetector.SplitLines(mergedContent).Length, "incomplete")
				{
					TotalMergeOperations = mergeCount - 1,
					InitialFileGroups = initialFileGroups,
					TotalFilesMerged = totalFilesMerged,
					Operations = operations.AsReadOnly()
				};
			}
		}

		// Merge completed successfully
		FileGroup finalGroup = remainingGroups[0];
		string finalContent = fileSystem.File.ReadAllText(finalGroup.FilePaths.First());
		string[] finalLines = LineEndingDetector.SplitLines(finalContent);

		return new MergeCompletionResult(true, finalContent, finalLines.Length, Path.GetFileName(finalGroup.FilePaths.First()))
		{
			TotalMergeOperations = mergeCount - 1,
			InitialFileGroups = initialFileGroups,
			TotalFilesMerged = totalFilesMerged,
			Operations = operations.AsReadOnly()
		};
	}

	/// <summary>
	/// Prepares file groups for iterative merging by finding unique versions
	/// </summary>
	/// <param name="directory">Directory containing the files</param>
	/// <param name="fileName">Filename pattern to search for</param>
	/// <param name="fileSystem">File system abstraction (optional)</param>
	/// <returns>Collection of unique file groups, or null if insufficient files found</returns>
	public static IReadOnlyCollection<FileGroup>? PrepareFileGroupsForMerging(string directory, string fileName, IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(directory);
		Ensure.NotNull(fileName);

		// Use provided fileSystem or get the default one
		fileSystem ??= FileSystemProvider.Current;

		if (!fileSystem.Directory.Exists(directory))
		{
			return null;
		}

		IReadOnlyCollection<string> files = FileFinder.FindFiles(directory, fileName, fileSystem);
		List<string> filesList = [.. files];

		if (filesList.Count < 2)
		{
			return null; // Need at least 2 versions to merge
		}

		// Group files by hash to find unique versions
		IReadOnlyCollection<FileGroup> fileGroups = FileDiffer.GroupFilesByHash(files, fileSystem);
		List<FileGroup> uniqueGroups = [.. fileGroups.Where(g => g.FilePaths.Count >= 1)];

		if (uniqueGroups.Count < 2)
		{
			return null; // All files are identical
		}

		return uniqueGroups;
	}

	/// <summary>
	/// Performs a merge with conflict resolution between two files or with existing merged content
	/// </summary>
	/// <param name="file1">First file to merge</param>
	/// <param name="file2">Second file to merge</param>
	/// <param name="existingMergedContent">Existing merged content (if any)</param>
	/// <param name="blockChoiceCallback">Callback function to get user's choice for each block</param>
	/// <param name="fileSystem">File system abstraction (optional)</param>
	/// <returns>The manually merged result, or null if cancelled</returns>
	/// <exception cref="BinaryContentException">Thrown when either side holds binary content.</exception>
	public static MergeResult? PerformMergeWithConflictResolution(
		string file1,
		string file2,
		string? existingMergedContent,
		Func<DiffPlex.Model.DiffBlock, BlockContext, int, BlockChoice> blockChoiceCallback,
		IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(file1);
		Ensure.NotNull(file2);
		Ensure.NotNull(blockChoiceCallback);

		// Use provided fileSystem or get the default one
		fileSystem ??= FileSystemProvider.Current;

		// Refuse binary content before it is read as text. The first side may be an accumulated merge
		// held in memory, which is text by construction, so only the files are checked, each in full.
		if ((existingMergedContent == null && BinaryContentDetector.IsBinaryFileContent(file1, fileSystem))
			|| BinaryContentDetector.IsBinaryFileContent(file2, fileSystem))
		{
			throw BinaryContentException.ForFiles(file1, file2);
		}

		// Read raw text on both sides so the line-ending style survives into the merge result.
		// Splitting on Environment.NewLine alone also left a stray carriage return on every line of
		// CRLF content read on a non-Windows host, which then travelled into the merged output.
		string content1 = existingMergedContent ?? fileSystem.File.ReadAllText(file1);
		string content2 = fileSystem.File.ReadAllText(file2);

		string[] lines1 = LineEndingDetector.SplitLines(content1);
		string[] lines2 = LineEndingDetector.SplitLines(content2);

		return BlockMerger.PerformManualBlockSelection(
			lines1,
			lines2,
			blockChoiceCallback,
			LineEndingDetector.Detect(content1, content2)) with
		{
			EndsWithLineEnding = LineEndingDetector.EndsWithLineEnding(content1, content2),
			// Accumulated content held in memory has no byte order mark of its own to report
			HasUtf8Bom = existingMergedContent == null
				? Utf8BomDetector.HasUtf8Bom(file1, file2, fileSystem)
				: Utf8BomDetector.HasUtf8Bom(file2, fileSystem),
		};
	}

	/// <summary>
	/// Describes a run that stopped because no remaining pair of versions may be merged as text.
	/// </summary>
	/// <param name="mergesDone">The number of merges already written before the run stopped.</param>
	/// <returns>The completion message.</returns>
	private static string NoMergeablePairMessage(int mergesDone)
	{
		const string Reason = "No two remaining versions may be merged as text: they have different names, or their content is binary, so they remain separate as intended.";

		if (mergesDone == 0)
		{
			return $"All files preserved safely - no merging needed.\n{Reason}";
		}

		string plural = mergesDone == 1 ? string.Empty : "s";
		return $"Completed {mergesDone} merge{plural}; the remaining versions are preserved separately.\n{Reason}";
	}
}
