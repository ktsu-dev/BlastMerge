// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Test;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using ktsu.BlastMerge.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

/// <summary>
/// Covers the paths of <see cref="FileFinder"/> the existing suite leaves untouched: a root that does
/// not exist, a root excluded by its own exclusion pattern, and a submodule check that cannot be made.
/// </summary>
[TestClass]
public class FileFinderCoverageTests : MockFileSystemTestBase
{
	/// <summary>
	/// Searching a directory that does not exist finds nothing rather than throwing.
	/// </summary>
	[TestMethod]
	public void FindFiles_MissingRoot_ReturnsEmpty()
	{
		string missing = Path.Join(TestDirectory, "missing");

		Assert.IsEmpty(FileFinder.FindFiles(missing, "*.txt", MockFileSystem));
	}

	/// <summary>
	/// The exclusion-aware search finds nothing in a directory that does not exist, rather than throwing.
	/// </summary>
	[TestMethod]
	public void FindFiles_WithExclusions_MissingRoot_ReturnsEmpty()
	{
		string missing = Path.Join(TestDirectory, "missing");
		IReadOnlyCollection<string> exclusions = [];

		Assert.IsEmpty(FileFinder.FindFiles(missing, "*.txt", exclusions, progressCallback: null));
	}

	/// <summary>
	/// A relative pattern naming the search root doesn't exclude it: relative patterns are matched below the
	/// root (ktsu-dev/BlastMerge#72). An absolute pattern naming the root still excludes the whole search.
	/// </summary>
	[TestMethod]
	public void FindFiles_WithExclusions_RootNamedByPattern_IsExcludedOnlyByAnAbsolutePattern()
	{
		string root = CreateDirectory("excludedroot");
		CreateFile(Path.Join("excludedroot", "file.txt"), "x");
		CreateFile(Path.Join("excludedroot", "nested", "file.txt"), "y");
		IReadOnlyCollection<string> relativeExclusions = ["excludedroot"];
		IReadOnlyCollection<string> absoluteExclusions = [Path.GetFullPath(root).Replace(Path.DirectorySeparatorChar, '/')];
		List<string> reported = [];

		IReadOnlyCollection<string> excluded = FileFinder.FindFiles(root, "file.txt", absoluteExclusions, reported.Add);

		Assert.IsEmpty(excluded);
		Assert.IsEmpty(reported);
		Assert.HasCount(2, FileFinder.FindFiles(root, "file.txt", relativeExclusions, progressCallback: null));
	}

	/// <summary>
	/// When a directory's submodule marker cannot be checked, the directory is searched as an ordinary one.
	/// </summary>
	[TestMethod]
	public void FindFiles_SubmoduleCheckFails_SearchesDirectoryAnyway()
	{
		string root = Path.Join(TestDirectory, "root");
		string child = Path.Join(root, "child");
		string found = Path.Join(child, "file.txt");

		Mock<IDirectory> directory = new();
		directory.Setup(d => d.GetFiles(root, "file.txt", SearchOption.TopDirectoryOnly)).Returns([]);
		directory.Setup(d => d.GetFiles(child, "file.txt", SearchOption.TopDirectoryOnly)).Returns([found]);
		directory.Setup(d => d.GetDirectories(root)).Returns([child]);
		directory.Setup(d => d.GetDirectories(child)).Returns([]);

		Mock<IPath> path = new();
		path.Setup(p => p.Combine(It.IsAny<string>(), It.IsAny<string>())).Throws(new ArgumentException("bad path"));

		Mock<IDirectoryInfo> childInfo = new();
		childInfo.Setup(i => i.Attributes).Returns(FileAttributes.Directory);
		Mock<IDirectoryInfoFactory> directoryInfo = new();
		directoryInfo.Setup(f => f.New(child)).Returns(childInfo.Object);

		Mock<IFileSystem> fileSystem = new();
		fileSystem.Setup(f => f.Directory).Returns(directory.Object);
		fileSystem.Setup(f => f.DirectoryInfo).Returns(directoryInfo.Object);
		fileSystem.Setup(f => f.Path).Returns(path.Object);

		IReadOnlyCollection<string> files = FileFinder.FindFiles(root, "file.txt", fileSystem.Object);

		Assert.AreSequenceEqual([found], files);
	}

	/// <summary>
	/// Builds a file system with a root holding one child folder that holds one file, whose
	/// directory info for the child comes from <paramref name="childInfo"/>.
	/// </summary>
	private (IFileSystem FileSystem, string Root, string Found) CreateSingleChildFileSystem(Action<Mock<IDirectoryInfoFactory>, string> childInfo)
	{
		string root = Path.Join(TestDirectory, "root");
		string child = Path.Join(root, "child");
		string found = Path.Join(child, "file.txt");

		Mock<IDirectory> directory = new();
		directory.Setup(d => d.GetFiles(root, "file.txt", SearchOption.TopDirectoryOnly)).Returns([]);
		directory.Setup(d => d.GetFiles(child, "file.txt", SearchOption.TopDirectoryOnly)).Returns([found]);
		directory.Setup(d => d.GetDirectories(root)).Returns([child]);
		directory.Setup(d => d.GetDirectories(child)).Returns([]);
		directory.Setup(d => d.Exists(root)).Returns(true);

		Mock<IDirectoryInfoFactory> directoryInfo = new();
		childInfo(directoryInfo, child);

		Mock<IFileSystem> fileSystem = new();
		fileSystem.Setup(f => f.Directory).Returns(directory.Object);
		fileSystem.Setup(f => f.DirectoryInfo).Returns(directoryInfo.Object);
		fileSystem.Setup(f => f.Path).Returns(new FileSystem().Path);
		fileSystem.Setup(f => f.File).Returns(new Mock<IFile>().Object);

		return (fileSystem.Object, root, found);
	}

	/// <summary>
	/// A folder whose link state can't be read is searched as an ordinary one (#65).
	/// </summary>
	[TestMethod]
	public void FindFiles_LinkCheckFails_SearchesDirectoryAnyway()
	{
		(IFileSystem fileSystem, string root, string found) = CreateSingleChildFileSystem(
			(factory, child) => factory.Setup(f => f.New(child)).Throws(new IOException("unreadable")));

		Assert.AreSequenceEqual([found], FileFinder.FindFiles(root, "file.txt", fileSystem));
		Assert.AreSequenceEqual([found], FileFinder.FindFiles([], root, "file.txt", [], fileSystem));
	}

	/// <summary>
	/// A folder that is a link, a symlink or a Windows junction, is never entered (#65). On net9.0
	/// and net10.0 both report a <c>LinkTarget</c>.
	/// </summary>
	[TestMethod]
	[DataRow(FileAttributes.Directory)]
	[DataRow(FileAttributes.Directory | FileAttributes.ReparsePoint)]
	public void FindFiles_LinkedDirectory_IsNotEntered(FileAttributes attributes)
	{
		(IFileSystem fileSystem, string root, _) = CreateSingleChildFileSystem((factory, child) =>
			factory.Setup(f => f.New(child)).Returns(CreateDirectoryInfo("..", attributes)));

		Assert.IsEmpty(FileFinder.FindFiles(root, "file.txt", fileSystem));
		Assert.IsEmpty(FileFinder.FindFiles([], root, "file.txt", [], fileSystem));
	}

	/// <summary>
	/// A reparse point that is not a link is searched (#189). On Windows, OneDrive Files On-Demand
	/// folders and VFS for Git / ProjFS checkouts carry the reparse-point attribute with no link
	/// target, and skipping them left whole subtrees out of every search without a word.
	/// </summary>
	[TestMethod]
	[DataRow(FileAttributes.Directory | FileAttributes.ReparsePoint)]
	[DataRow(FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)]
	public void FindFiles_ReparsePointWithoutLinkTarget_IsSearched(FileAttributes attributes)
	{
		(IFileSystem fileSystem, string root, string found) = CreateSingleChildFileSystem((factory, child) =>
			factory.Setup(f => f.New(child)).Returns(CreateDirectoryInfo(linkTarget: null, attributes)));

		Assert.AreSequenceEqual([found], FileFinder.FindFiles(root, "file.txt", fileSystem));
		Assert.AreSequenceEqual([found], FileFinder.FindFiles([], root, "file.txt", [], fileSystem));
	}

	private static IDirectoryInfo CreateDirectoryInfo(string? linkTarget, FileAttributes attributes)
	{
		Mock<IDirectoryInfo> info = new();
		info.Setup(i => i.LinkTarget).Returns(linkTarget);
		info.Setup(i => i.Attributes).Returns(attributes);
		return info.Object;
	}

	/// <summary>
	/// A repository's own <c>config</c> under <c>.git</c> is never found as a copy of a project's
	/// <c>config</c>, so it can't be offered for merging into another repository.
	/// </summary>
	[TestMethod]
	public void FindFiles_SkipsGitDirectories()
	{
		string root = CreateDirectory("dev");
		string configA = CreateFile(Path.Join("dev", "a", "config"), "x");
		string configB = CreateFile(Path.Join("dev", "b", "config"), "x");
		CreateFile(Path.Join("dev", "a", ".git", "config"), "[remote \"origin\"]\n\turl = https://example.com/a.git");
		CreateFile(Path.Join("dev", "b", ".git", "config"), "[remote \"origin\"]\n\turl = https://example.com/b.git");
		CreateFile(Path.Join("dev", "b", ".git", "modules", "sub", "config"), "y");

		IReadOnlyCollection<string> files = FileFinder.FindFiles(root, "config", MockFileSystem);

		CollectionAssert.AreEquivalent(new[] { configA, configB }, files.ToArray());
	}

	/// <summary>
	/// The exclusion-aware search skips <c>.git</c> and other version control metadata directories
	/// even when no exclusion pattern names them.
	/// </summary>
	[TestMethod]
	public void FindFiles_WithExclusions_SkipsVersionControlDirectories()
	{
		string root = CreateDirectory("repos");
		string kept = CreateFile(Path.Join("repos", "a", "HEAD"), "x");
		CreateFile(Path.Join("repos", "a", ".git", "HEAD"), "ref: refs/heads/main");
		CreateFile(Path.Join("repos", "b", ".hg", "HEAD"), "y");
		CreateFile(Path.Join("repos", "c", ".svn", "HEAD"), "y");
		IReadOnlyCollection<string> noExclusions = [];

		IReadOnlyCollection<string> files = FileFinder.FindFiles(root, "HEAD", noExclusions, progressCallback: null);

		Assert.AreSequenceEqual([kept], files);
	}

	/// <summary>
	/// A linked worktree (<c>git worktree add</c>) has a <c>.git</c> file like a submodule, but it is a full
	/// checkout of its own, so both searches find its copies. A submodule is still skipped.
	/// </summary>
	[TestMethod]
	public void FindFiles_SearchesLinkedWorktreesButSkipsSubmodules()
	{
		string root = CreateDirectory("src");
		string main = CreateFile(Path.Join("src", "app", ".editorconfig"), "x");
		CreateFile(Path.Join("src", "app", ".git", "HEAD"), "ref: refs/heads/main");
		string release = CreateFile(Path.Join("src", "app-release", ".editorconfig"), "y");
		CreateFile(Path.Join("src", "app-release", ".git"), "gitdir: /home/u/src/app/.git/worktrees/app-release\n");
		string hotfix = CreateFile(Path.Join("src", "app-hotfix", ".editorconfig"), "z");
		CreateFile(Path.Join("src", "app-hotfix", ".git"), "gitdir: C:\\src\\app\\.git\\worktrees\\app-hotfix");
		CreateFile(Path.Join("src", "app", "lib", ".editorconfig"), "w");
		CreateFile(Path.Join("src", "app", "lib", ".git"), "gitdir: ../.git/modules/lib");
		string[] expected = [main, release, hotfix];

		CollectionAssert.AreEquivalent(expected, FileFinder.FindFiles(root, ".editorconfig", MockFileSystem).ToArray());
		CollectionAssert.AreEquivalent(expected, FileFinder.FindFiles([root], root, ".editorconfig", [], MockFileSystem).ToArray());
	}

	/// <summary>
	/// A <c>.git</c> file is taken for a worktree only when its <c>gitdir:</c> target is under a
	/// <c>worktrees</c> directory. Anything else, including a submodule named <c>worktrees</c> and a file
	/// with no <c>gitdir:</c> line, keeps the directory skipped.
	/// </summary>
	/// <param name="contents">The contents of the <c>.git</c> file</param>
	/// <param name="isWorktree">Whether the file marks a linked worktree</param>
	[TestMethod]
	[DataRow("gitdir: /r/.git/worktrees/x", true)]
	[DataRow("gitdir: /r/bare.git/worktrees/x\n", true)]
	[DataRow("gitdir: /r/.git/modules/sub/worktrees/x", true)]
	[DataRow("gitdir: ../.git/modules/x", false)]
	[DataRow("gitdir: ../.git/modules/worktrees/x", false)]
	[DataRow("gitdir: /elsewhere/repo.git", false)]
	[DataRow("gitdir:", false)]
	[DataRow("not a git file", false)]
	public void IsLinkedWorktreeGitFile_ClassifiesGitdirTargets(string contents, bool isWorktree)
	{
		string gitFile = CreateFile(Path.Join("d", ".git"), contents);

		Assert.AreEqual(isWorktree, FileFinder.IsLinkedWorktreeGitFile(gitFile, MockFileSystem));
	}

	/// <summary>
	/// A <c>.git</c> file that can't be read is not taken for a worktree.
	/// </summary>
	[TestMethod]
	public void IsLinkedWorktreeGitFile_MissingFile_IsNotAWorktree() =>
		Assert.IsFalse(FileFinder.IsLinkedWorktreeGitFile(Path.Join(TestDirectory, "none", ".git"), MockFileSystem));
}
