// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Test;

using System;
using System.IO;
using System.IO.Abstractions;
using System.Threading.Tasks;
using ktsu.BlastMerge.Models;
using ktsu.BlastMerge.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

/// <summary>
/// Directory links under a recursive directory compare, run against the real file system so the
/// links are real (#120). The compare walks the tree itself, apart from <see cref="FileFinder"/>.
/// </summary>
[TestClass]
public class FileDifferSymlinkTests
{
	private string root = null!;

	[TestInitialize]
	public void Setup() => root = Directory.CreateTempSubdirectory("blastmerge-compare-").FullName;

	[TestCleanup]
	public void Cleanup() => Directory.Delete(root, recursive: true);

	/// <summary>
	/// Creates a directory symlink, or marks the test inconclusive where the platform won't allow it
	/// (Windows without Developer Mode or elevation).
	/// </summary>
	private static void Link(string path, string target)
	{
		try
		{
			Directory.CreateSymbolicLink(path, target);
		}
		catch (IOException ex)
		{
			Assert.Inconclusive($"Cannot create a directory symlink here: {ex.Message}");
		}
		catch (UnauthorizedAccessException ex)
		{
			Assert.Inconclusive($"Cannot create a directory symlink here: {ex.Message}");
		}
	}

	private (string First, string Second) CreatePair()
	{
		string first = Path.Join(root, "a");
		string second = Path.Join(root, "b");
		foreach ((string dir, string top) in new[] { (first, "1"), (second, "2") })
		{
			Directory.CreateDirectory(Path.Join(dir, "sub"));
			File.WriteAllText(Path.Join(dir, "sub", "x.txt"), "1");
			File.WriteAllText(Path.Join(dir, "top.txt"), top);
		}

		return (first, second);
	}

	/// <summary>
	/// Runs a compare that may never finish without the fix, failing rather than hanging the test run.
	/// </summary>
	private static DirectoryComparisonResult WithinTenSeconds(Func<DirectoryComparisonResult> compare)
	{
		Task<DirectoryComparisonResult> task = Task.Run(compare);
		Assert.IsTrue(task.Wait(TimeSpan.FromSeconds(10)), "The compare did not finish within 10 seconds");
		return task.Result;
	}

	private static void AssertOnlyTheRealFiles(DirectoryComparisonResult result)
	{
		string summary = $"same=[{string.Join(", ", result.SameFiles)}] modified=[{string.Join(", ", result.ModifiedFiles)}] only1=[{string.Join(", ", result.OnlyInDir1)}] only2=[{string.Join(", ", result.OnlyInDir2)}]";
		Assert.AreSequenceEqual([Path.Join("sub", "x.txt")], result.SameFiles, summary);
		Assert.AreSequenceEqual(["top.txt"], result.ModifiedFiles, summary);
		Assert.IsEmpty(result.OnlyInDir1, summary);
		Assert.IsEmpty(result.OnlyInDir2, summary);
	}

	[TestMethod]
	public void FindDifferences_Recursive_AncestorLink_ListsNoPhantomFiles()
	{
		(string first, string second) = CreatePair();
		Link(Path.Join(first, "sub", "loop"), first);

		DirectoryComparisonResult result = WithinTenSeconds(() => FileDiffer.FindDifferences(first, second, "*.txt", recursive: true, new FileSystem()));

		AssertOnlyTheRealFiles(result);
	}

	[TestMethod]
	public void FindDifferences_Recursive_SelfAndParentLinks_Terminates()
	{
		(string first, string second) = CreatePair();
		Link(Path.Join(first, "sub", "up"), "..");
		Link(Path.Join(first, "sub", "self"), ".");

		DirectoryComparisonResult result = WithinTenSeconds(() => FileDiffer.FindDifferences(first, second, "*.txt", recursive: true, new FileSystem()));

		AssertOnlyTheRealFiles(result);
	}

	/// <summary>
	/// One subdirectory the compare can't list leaves the rest of the compare standing.
	/// </summary>
	[TestMethod]
	public void FindDifferences_Recursive_UnreadableSubdirectory_ComparesTheRest()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Denying a directory listing needs an ACL edit on Windows.");
			return;
		}

		(string first, string second) = CreatePair();
		string locked = Path.Join(first, "locked");
		Directory.CreateDirectory(locked);
		File.SetUnixFileMode(locked, UnixFileMode.None);
		try
		{
			try
			{
				_ = Directory.GetFiles(locked);
				Assert.Inconclusive("This process can list a directory with no permissions (it runs as root).");
			}
			catch (UnauthorizedAccessException)
			{
				// The directory is unreadable, which is what the test needs
			}

			DirectoryComparisonResult result = FileDiffer.FindDifferences(first, second, "*.txt", recursive: true, new FileSystem());

			AssertOnlyTheRealFiles(result);
		}
		finally
		{
			File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	/// <summary>
	/// The same as <see cref="FindDifferences_Recursive_UnreadableSubdirectory_ComparesTheRest"/>
	/// through a file system that refuses the listing, so it also runs as root and on Windows.
	/// </summary>
	[TestMethod]
	public void FindDifferences_Recursive_SubdirectoryListingRefused_ComparesTheRest()
	{
		(string first, string second) = CreatePair();
		string locked = Path.Join(first, "locked");

		Mock<IDirectory> directory = new();
		directory.Setup(d => d.Exists(It.IsAny<string>())).Returns(true);
		directory.Setup(d => d.GetFiles(first, "*.txt", SearchOption.TopDirectoryOnly)).Returns([Path.Join(first, "top.txt")]);
		directory.Setup(d => d.GetFiles(second, "*.txt", SearchOption.TopDirectoryOnly)).Returns([Path.Join(second, "top.txt")]);
		directory.Setup(d => d.GetDirectories(first)).Returns([locked]);
		directory.Setup(d => d.GetDirectories(second)).Returns([]);
		directory.Setup(d => d.GetFiles(locked, "*.txt", SearchOption.TopDirectoryOnly)).Throws(new UnauthorizedAccessException("denied"));

		Mock<IDirectoryInfo> lockedInfo = new();
		lockedInfo.Setup(i => i.LinkTarget).Returns((string?)null);
		Mock<IDirectoryInfoFactory> directoryInfo = new();
		directoryInfo.Setup(f => f.New(locked)).Returns(lockedInfo.Object);

		Mock<IFileSystem> fileSystem = new();
		fileSystem.Setup(f => f.Directory).Returns(directory.Object);
		fileSystem.Setup(f => f.DirectoryInfo).Returns(directoryInfo.Object);
		fileSystem.Setup(f => f.Path).Returns(new FileSystem().Path);
		fileSystem.Setup(f => f.File).Returns(new FileSystem().File);

		DirectoryComparisonResult result = FileDiffer.FindDifferences(first, second, "*.txt", recursive: true, fileSystem.Object);

		Assert.AreSequenceEqual(["top.txt"], result.ModifiedFiles);
		Assert.IsEmpty(result.OnlyInDir1);
		Assert.IsEmpty(result.OnlyInDir2);
	}

	/// <summary>
	/// Builds a file system over a real pair from <see cref="CreatePair"/> whose first side holds one
	/// extra subdirectory, set up by <paramref name="configure"/>.
	/// </summary>
	private (IFileSystem FileSystem, string First, string Second) CreateMockedPair(Action<Mock<IDirectory>, Mock<IDirectoryInfoFactory>, string, string> configure)
	{
		(string first, string second) = CreatePair();
		string extra = Path.Join(first, "extra");

		Mock<IDirectory> directory = new();
		directory.Setup(d => d.Exists(It.IsAny<string>())).Returns(true);
		directory.Setup(d => d.GetFiles(first, "*.txt", SearchOption.TopDirectoryOnly)).Returns([Path.Join(first, "top.txt")]);
		directory.Setup(d => d.GetFiles(second, "*.txt", SearchOption.TopDirectoryOnly)).Returns([Path.Join(second, "top.txt")]);
		directory.Setup(d => d.GetDirectories(first)).Returns([extra]);
		directory.Setup(d => d.GetDirectories(second)).Returns([]);
		Mock<IDirectoryInfoFactory> directoryInfo = new();
		configure(directory, directoryInfo, first, extra);

		Mock<IFileSystem> fileSystem = new();
		fileSystem.Setup(f => f.Directory).Returns(directory.Object);
		fileSystem.Setup(f => f.DirectoryInfo).Returns(directoryInfo.Object);
		fileSystem.Setup(f => f.Path).Returns(new FileSystem().Path);
		fileSystem.Setup(f => f.File).Returns(new FileSystem().File);
		return (fileSystem.Object, first, second);
	}

	/// <summary>
	/// A compare whose own root can't be listed still fails, rather than reporting an empty side.
	/// </summary>
	[TestMethod]
	public void FindDifferences_Recursive_RootListingRefused_Throws()
	{
		(IFileSystem fileSystem, string first, string second) = CreateMockedPair((directory, _, root, _) =>
			directory.Setup(d => d.GetFiles(root, "*.txt", SearchOption.TopDirectoryOnly)).Throws(new UnauthorizedAccessException("denied")));

		_ = Assert.ThrowsExactly<UnauthorizedAccessException>(() => FileDiffer.FindDifferences(first, second, "*.txt", recursive: true, fileSystem));
	}

	/// <summary>
	/// A subdirectory whose link state can't be read is searched as an ordinary one, as
	/// <see cref="FileFinder"/> does.
	/// </summary>
	[TestMethod]
	public void FindDifferences_Recursive_LinkCheckFails_SearchesDirectoryAnyway()
	{
		(IFileSystem fileSystem, string first, string second) = CreateMockedPair((directory, directoryInfo, _, extra) =>
		{
			directoryInfo.Setup(f => f.New(extra)).Throws(new IOException("unreadable"));
			directory.Setup(d => d.GetFiles(extra, "*.txt", SearchOption.TopDirectoryOnly)).Returns([Path.Join(extra, "found.txt")]);
			directory.Setup(d => d.GetDirectories(extra)).Returns([]);
		});

		DirectoryComparisonResult result = FileDiffer.FindDifferences(first, second, "*.txt", recursive: true, fileSystem);

		Assert.AreSequenceEqual([Path.Join("extra", "found.txt")], result.OnlyInDir1);
	}
}
