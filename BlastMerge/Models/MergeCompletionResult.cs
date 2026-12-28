// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Models;

/// <summary>
/// Represents the completion status of an iterative merge
/// </summary>
/// <param name="IsSuccessful"> Gets whether the merge completed successfully </param>
/// <param name="FinalMergedContent"> Gets the final merged content </param>
/// <param name="FinalLineCount"> Gets the number of lines in the final result </param>
/// <param name="OriginalFileName"> Gets the original filename being merged </param>
public record MergeCompletionResult(bool IsSuccessful, string? FinalMergedContent, int FinalLineCount, string OriginalFileName)
{
	/// <summary>
	/// Gets or sets the total number of merge operations performed
	/// </summary>
	public int TotalMergeOperations { get; init; }

	/// <summary>
	/// Gets or sets the initial number of file groups before merging
	/// </summary>
	public int InitialFileGroups { get; init; }

	/// <summary>
	/// Gets or sets the total number of files that were merged
	/// </summary>
	public int TotalFilesMerged { get; init; }

	/// <summary>
	/// Gets or sets the list of merge operations performed
	/// </summary>
	public IReadOnlyList<MergeOperationSummary> Operations { get; init; } = [];

	/// <summary>
	/// Gets the number of differing versions that were left unmerged because their content is binary or not
	/// valid UTF-8, when the run stopped for want of a mergeable pair
	/// </summary>
	public int UnmergedBinaryVersions { get; init; }

	/// <summary>
	/// Gets the files of the versions counted by <see cref="UnmergedBinaryVersions"/>
	/// </summary>
	public IReadOnlyList<string> UnmergedBinaryFiles { get; init; } = [];
}
