// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Test;

using System;
using System.IO;
using System.Linq;
using ktsu.BlastMerge.Models;
using ktsu.BlastMerge.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// A batch must not report differing versions it could not merge, because they are binary or not valid
/// UTF-8, as merged (ktsu-dev/BlastMerge#104).
/// </summary>
[TestClass]
public class BatchProcessorUnmergedBinaryTests : MockFileSystemTestBase
{
	private static readonly Action<MergeSessionStatus> IgnoreStatus = _ => { };
	private static readonly Func<bool> KeepGoing = () => true;

	/// <summary>
	/// Windows-1252 text: "café", then a line that differs per copy. 0xE9 is not valid UTF-8.
	/// </summary>
	private static byte[] Windows1252Notes(char lastLine) => [0x63, 0x61, 0x66, 0xE9, 0x0A, (byte)lastLine, 0x0A];

	private string WriteBytes(string relativePath, byte[] content)
	{
		string path = Path.Join(TestDirectory, relativePath);
		MockFileSystem.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		MockFileSystem.File.WriteAllBytes(path, content);
		return path;
	}

	[TestMethod]
	public void ProcessBatchWithDiscretePhases_DifferingNonUtf8Versions_AreNotReportedAsMerged()
	{
		string first = WriteBytes(Path.Join("r1", "notes.txt"), Windows1252Notes('x'));
		string second = WriteBytes(Path.Join("r2", "notes.txt"), Windows1252Notes('y'));
		BatchConfiguration batch = new() { Name = "legacy", FilePatterns = ["notes.txt"] };
		int merges = 0;

		BatchResult result = BatchProcessor.ProcessBatchWithDiscretePhases(
			batch,
			TestDirectory,
			(_, _, _) =>
			{
				merges++;
				return null;
			},
			IgnoreStatus,
			KeepGoing,
			fileSystem: MockFileSystem);

		Assert.AreEqual(0, merges, "Neither version can be merged as text");
		PatternResult pattern = result.PatternResults.Single();
		Assert.IsFalse(pattern.Success, $"Nothing was merged, so the pattern did not succeed. Message: {pattern.Message}");
		Assert.AreNotEqual("Merge completed successfully", pattern.Message);
		Assert.AreEqual("Versions differ, but 2 versions are binary or not valid UTF-8, so none were merged", pattern.Message);
		CollectionAssert.AreEquivalent(new[] { first, second }, pattern.SkippedBinaryFiles.ToArray());
		Assert.IsFalse(result.Success, "A batch whose files still differ is not reported as a success");
	}

	[TestMethod]
	public void ProcessBatchWithDiscretePhases_TextMergedButANonUtf8VersionDiffers_SaysItWasLeftUnmerged()
	{
		CreateFile(Path.Join("r1", "notes.txt"), "a\nb\n");
		CreateFile(Path.Join("r2", "notes.txt"), "a\nc\n");
		string legacy = WriteBytes(Path.Join("r3", "notes.txt"), Windows1252Notes('z'));
		BatchConfiguration batch = new() { Name = "mixed", FilePatterns = ["notes.txt"] };
		int merges = 0;

		BatchResult result = BatchProcessor.ProcessBatchWithDiscretePhases(
			batch,
			TestDirectory,
			(_, _, _) =>
			{
				merges++;
				return new MergeResult(["a", "b", "c"], []);
			},
			IgnoreStatus,
			KeepGoing,
			fileSystem: MockFileSystem);

		Assert.AreEqual(1, merges, "The two text versions are merged");
		PatternResult pattern = result.PatternResults.Single();
		Assert.IsFalse(pattern.Success, $"A version still differs. Message: {pattern.Message}");
		Assert.AreEqual("Merged 1 time, but 1 version is binary or not valid UTF-8 and left unmerged", pattern.Message);
		CollectionAssert.AreEqual(new[] { legacy }, pattern.SkippedBinaryFiles.ToArray());
	}

	[TestMethod]
	public void ProcessBatchWithDiscretePhases_DifferingTextVersions_StillReportAMerge()
	{
		CreateFile(Path.Join("r1", "notes.txt"), "a\nb\n");
		CreateFile(Path.Join("r2", "notes.txt"), "a\nc\n");
		BatchConfiguration batch = new() { Name = "text", FilePatterns = ["notes.txt"] };

		BatchResult result = BatchProcessor.ProcessBatchWithDiscretePhases(
			batch,
			TestDirectory,
			(_, _, _) => new MergeResult(["a", "b", "c"], []),
			IgnoreStatus,
			KeepGoing,
			fileSystem: MockFileSystem);

		PatternResult pattern = result.PatternResults.Single();
		Assert.IsTrue(pattern.Success);
		Assert.AreEqual("Merge completed successfully", pattern.Message);
		Assert.IsEmpty(pattern.SkippedBinaryFiles);
	}
}
