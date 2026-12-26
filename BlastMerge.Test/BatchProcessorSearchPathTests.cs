// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Test;

using System.Collections.Generic;
using System.IO;
using System.Linq;
using ktsu.BlastMerge.Models;
using ktsu.BlastMerge.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// A batch's search paths that are missing or relative (ktsu-dev/BlastMerge#103).
/// </summary>
[TestClass]
public class BatchProcessorSearchPathTests : MockFileSystemTestBase
{
	private string batchDirectory = null!;
	private string present = null!;
	private string missing = null!;

	protected override void InitializeFileSystem()
	{
		batchDirectory = Path.Combine(TestDirectory, "repos");
		present = Path.Combine(batchDirectory, "a");
		missing = Path.Combine(batchDirectory, "b");

		MockFileSystem.AddFile(Path.Combine(present, "one", "file.txt"), new("one"));
		MockFileSystem.AddFile(Path.Combine(present, "two", "file.txt"), new("two"));
	}

	private static BatchConfiguration Batch(params string[] searchPaths) => new()
	{
		Name = "Sync",
		FilePatterns = ["file.txt"],
		SearchPaths = [.. searchPaths],
		SkipEmptyPatterns = false,
	};

	private BatchResult RunDiscrete(BatchConfiguration batch, List<string>? progress = null) =>
		BatchProcessor.ProcessBatchWithDiscretePhases(
			batch,
			batchDirectory,
			(_, _, _) => new MergeResult(["merged"], []),
			_ => { },
			() => true,
			progress is null ? null : progress.Add,
			fileSystem: MockFileSystem);

	private BatchResult RunSequential(BatchConfiguration batch) =>
		BatchProcessor.ProcessBatch(
			batch,
			batchDirectory,
			(_, _, _) => new MergeResult(["merged"], []),
			_ => { },
			() => true,
			fileSystem: MockFileSystem);

	[TestMethod]
	public void DiscretePhases_OneSearchPathMissing_ProcessesTheOtherAndNamesTheMissingOne()
	{
		List<string> progress = [];

		BatchResult result = RunDiscrete(Batch(present, missing), progress);

		Assert.AreEqual(2, result.PatternResults.Sum(pattern => pattern.FilesFound), "the existing search path should still be searched");
		CollectionAssert.AreEqual(new[] { missing }, result.MissingSearchPaths.ToArray());
		StringAssert.Contains(result.Summary, missing);
		Assert.IsTrue(progress.Any(line => line.Contains(missing)), "the missing path should be reported while the batch runs");
	}

	[TestMethod]
	public void DiscretePhases_EverySearchPathMissing_Fails()
	{
		BatchResult result = RunDiscrete(Batch(missing, Path.Combine(batchDirectory, "c")));

		Assert.IsFalse(result.Success, "a batch that can search none of its paths has not synced anything");
		StringAssert.Contains(result.Summary, missing);
		Assert.HasCount(2, result.MissingSearchPaths);
	}

	[TestMethod]
	public void Sequential_EverySearchPathMissing_Fails()
	{
		BatchResult result = RunSequential(Batch(missing));

		Assert.IsFalse(result.Success);
		StringAssert.Contains(result.Summary, missing);
	}

	[TestMethod]
	public void Sequential_OneSearchPathMissing_NamesItInTheResult()
	{
		BatchResult result = RunSequential(Batch(present, missing));

		CollectionAssert.AreEqual(new[] { missing }, result.MissingSearchPaths.ToArray());
		StringAssert.Contains(result.Summary, missing);
	}

	[TestMethod]
	public void RelativeSearchPath_ResolvesAgainstTheBatchDirectory_NotTheCurrentDirectory()
	{
		string elsewhere = Path.Combine(TestDirectory, "elsewhere");
		MockFileSystem.AddFile(Path.Combine(elsewhere, "a", "decoy", "file.txt"), new("decoy"));
		MockFileSystem.Directory.SetCurrentDirectory(elsewhere);

		BatchResult result = RunDiscrete(Batch("a"));

		Assert.AreEqual(2, result.PatternResults.Sum(pattern => pattern.FilesFound), "\"a\" should mean <batch directory>/a");
		Assert.IsEmpty(result.MissingSearchPaths);
	}

	[TestMethod]
	public void FindFiles_RelativeSearchPath_ResolvesAgainstTheRootDirectory()
	{
		MockFileSystem.Directory.SetCurrentDirectory(TestDirectory);

		IReadOnlyCollection<string> files = FileFinder.FindFiles(["a"], batchDirectory, "file.txt", [], MockFileSystem);

		Assert.HasCount(2, files);
	}
}
