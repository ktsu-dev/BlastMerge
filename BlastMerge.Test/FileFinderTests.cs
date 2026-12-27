// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Test;

using System.IO;
using System.Linq;
using ktsu.BlastMerge.Services;
using ktsu.BlastMerge.Test.Adapters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[TestClass]
public class FileFinderTests : MockFileSystemTestBase
{
	private FileFinderAdapter _fileFinderAdapter = null!;

	protected override void InitializeFileSystem()
	{
		// Create test files with the same name in different directories
		CreateFile(Path.Combine("test.txt"), "Root test file");
		CreateFile(Path.Combine("Subdir1", "test.txt"), "Subdir1 test file");
		CreateFile(Path.Combine("Subdir2", "test.txt"), "Subdir2 test file");
		CreateFile(Path.Combine("Subdir1", "NestedSubdir", "test.txt"), "Nested test file");

		// Create some files with different names
		CreateFile(Path.Combine("other.txt"), "Other file");
		CreateFile(Path.Combine("Subdir1", "different.txt"), "Different file");

		// Create additional structure for search path and exclusion tests
		CreateFile(Path.Combine("bin", "test.txt"), "Bin test file");
		CreateFile(Path.Combine("obj", "test.txt"), "Obj test file");
		CreateFile(Path.Combine("temp", "test.txt"), "Temp test file");
		CreateFile(Path.Combine("node_modules", "test.txt"), "Node modules test file");
		CreateFile(Path.Combine("SearchPath1", "test.txt"), "Search path 1 test file");
		CreateFile(Path.Combine("SearchPath2", "test.txt"), "Search path 2 test file");

		// Initialize the adapter
		_fileFinderAdapter = new FileFinderAdapter(MockFileSystem);
	}

	[TestMethod]
	public void FindFiles_NonExistingFileName_ReturnsEmptyCollection()
	{
		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(TestDirectory, "nonexistent.txt");

		// Assert
		Assert.AreEqual(0, files.Count, "Should return empty collection for non-existent files");
	}

	[TestMethod]
	public void FindFiles_NonExistentDirectory_ReturnsEmptyCollection()
	{
		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(Path.Combine(TestDirectory, "NonExistentDir"), "test.txt");

		// Assert
		Assert.AreEqual(0, files.Count, "Should return empty collection for non-existent directory");
	}

	[TestMethod]
	public void FindFiles_WithWildcard_ReturnsAllMatches()
	{
		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(TestDirectory, "*.txt");

		// Assert
		Assert.AreEqual(12, files.Count, "Should find all 12 .txt files");
	}

	[TestMethod]
	public void FindFiles_SkipsGitSubmodules()
	{
		// Arrange - Create a submodule structure
		string submoduleDir = Path.Combine(TestDirectory, "MySubmodule");
		MockFileSystem.Directory.CreateDirectory(submoduleDir);

		// Create a .git file (not directory) which indicates this is a submodule
		MockFileSystem.File.WriteAllText(Path.Combine(submoduleDir, ".git"), "gitdir: ../.git/modules/MySubmodule");

		// Create a test file inside the submodule that should be skipped
		CreateFile(Path.Combine("MySubmodule", "test.txt"), "Submodule test file");

		// Create another file in a nested directory within the submodule
		CreateFile(Path.Combine("MySubmodule", "SubDir", "test.txt"), "Nested submodule test file");

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(TestDirectory, "test.txt");

		// Assert
		Assert.AreEqual(10, files.Count, "Should find 10 test.txt files, excluding those in submodules");
		Assert.IsFalse(files.Any(f => f.Contains("MySubmodule")), "Should not include files from submodule directories");
	}

	[TestMethod]
	public void FindFiles_IncludesRegularGitRepositories()
	{
		// Arrange - Create a regular git repository (not a submodule)
		string gitRepoDir = Path.Combine(TestDirectory, "MyGitRepo");
		MockFileSystem.Directory.CreateDirectory(gitRepoDir);

		// Create a .git directory (not file) which indicates this is a regular git repo, not a submodule
		MockFileSystem.Directory.CreateDirectory(Path.Combine(gitRepoDir, ".git"));

		// Create a test file inside the git repo that should be included
		CreateFile(Path.Combine("MyGitRepo", "test.txt"), "Git repo test file");

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(TestDirectory, "test.txt");

		// Assert
		Assert.AreEqual(11, files.Count, "Should find 11 test.txt files, including those in regular git repositories");
		Assert.IsTrue(files.Any(f => f.Contains("MyGitRepo")), "Should include files from regular git repository directories");
	}

	[TestMethod]
	public void FindFiles_HandlesMultipleSubmodules()
	{
		// Arrange - Create multiple submodules
		string submodule1Dir = Path.Combine(TestDirectory, "Submodule1");
		string submodule2Dir = Path.Combine(TestDirectory, "Submodule2");
		MockFileSystem.Directory.CreateDirectory(submodule1Dir);
		MockFileSystem.Directory.CreateDirectory(submodule2Dir);

		// Create .git files for both submodules
		MockFileSystem.File.WriteAllText(Path.Combine(submodule1Dir, ".git"), "gitdir: ../.git/modules/Submodule1");
		MockFileSystem.File.WriteAllText(Path.Combine(submodule2Dir, ".git"), "gitdir: ../.git/modules/Submodule2");

		// Create test files in both submodules
		CreateFile(Path.Combine("Submodule1", "test.txt"), "Submodule1 test file");
		CreateFile(Path.Combine("Submodule2", "test.txt"), "Submodule2 test file");

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(TestDirectory, "test.txt");

		// Assert
		Assert.AreEqual(10, files.Count, "Should find 10 test.txt files, excluding both submodules");
		Assert.IsFalse(files.Any(f => f.Contains("Submodule1") || f.Contains("Submodule2")),
			"Should not include files from any submodule directories");
	}

	[TestMethod]
	public void FindFiles_SkipsNestedSubmodules()
	{
		// Arrange - Create a submodule within a regular directory
		string parentDir = Path.Combine(TestDirectory, "ParentDir");
		string nestedSubmoduleDir = Path.Combine(parentDir, "NestedSubmodule");
		MockFileSystem.Directory.CreateDirectory(nestedSubmoduleDir);

		// Create a .git file for the nested submodule
		MockFileSystem.File.WriteAllText(Path.Combine(nestedSubmoduleDir, ".git"), "gitdir: ../../.git/modules/NestedSubmodule");

		// Create test files
		CreateFile(Path.Combine("ParentDir", "test.txt"), "Parent directory test file");
		CreateFile(Path.Combine("ParentDir", "NestedSubmodule", "test.txt"), "Nested submodule test file");

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(TestDirectory, "test.txt");

		// Assert
		Assert.AreEqual(11, files.Count, "Should find 11 test.txt files, including parent dir but excluding nested submodule");
		Assert.IsTrue(files.Any(f => f.Contains(Path.Combine("ParentDir", "test.txt"))), "Should include files from parent directory");
		Assert.IsFalse(files.Any(f => f.Contains("NestedSubmodule")), "Should not include files from nested submodule");
	}

	[TestMethod]
	public void FindFiles_WithSearchPaths_ReturnsFilesFromSpecifiedPaths()
	{
		// Arrange
		string searchPath1 = Path.Combine(TestDirectory, "SearchPath1");
		string searchPath2 = Path.Combine(TestDirectory, "SearchPath2");
		IReadOnlyCollection<string> searchPaths = [searchPath1, searchPath2];
		IReadOnlyCollection<string> exclusionPatterns = [];

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(searchPaths, TestDirectory, "test.txt", exclusionPatterns);

		// Assert
		Assert.AreEqual(2, files.Count, "Should find 2 test.txt files from specified search paths");
		Assert.IsTrue(files.Any(f => f.Contains("SearchPath1")), "Should include files from SearchPath1");
		Assert.IsTrue(files.Any(f => f.Contains("SearchPath2")), "Should include files from SearchPath2");
		Assert.IsFalse(files.Any(f => f.Contains("Subdir1") || f.Contains("Subdir2")), "Should not include files from other directories");
	}

	[TestMethod]
	public void FindFiles_WithOverlappingSearchPaths_ReturnsEachFileOnce()
	{
		// Arrange: Subdir1 is also covered by the search of its parent
		IReadOnlyCollection<string> searchPaths = [TestDirectory, Path.Join(TestDirectory, "Subdir1")];
		IReadOnlyCollection<string> exclusionPatterns = [];
		IReadOnlyCollection<string> rootOnly = FileFinder.FindFiles([TestDirectory], TestDirectory, "test.txt", exclusionPatterns, MockFileSystem);

		// Act
		IReadOnlyCollection<string> files = FileFinder.FindFiles(searchPaths, TestDirectory, "test.txt", exclusionPatterns, MockFileSystem);

		// Assert
		Assert.AreEqual(files.Distinct().Count(), files.Count, "No file should be returned more than once");
		Assert.AreEqual(rootOnly.Count, files.Count, "The nested search path should add no files the parent search already found");
	}

	[TestMethod]
	public void FindFiles_WithEmptySearchPaths_UsesRootDirectory()
	{
		// Arrange
		IReadOnlyCollection<string> searchPaths = [];
		IReadOnlyCollection<string> exclusionPatterns = [];

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(searchPaths, TestDirectory, "test.txt", exclusionPatterns);

		// Assert
		Assert.AreEqual(10, files.Count, "Should find all 10 test.txt files when using root directory as fallback");
	}

	[TestMethod]
	public void FindFiles_WithExclusionPatterns_ExcludesMatchingPaths()
	{
		// Arrange
		IReadOnlyCollection<string> searchPaths = [];
		IReadOnlyCollection<string> exclusionPatterns = ["*/bin/*", "*/obj/*", "*/temp/*"];

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(searchPaths, TestDirectory, "test.txt", exclusionPatterns);

		// Assert
		Assert.AreEqual(7, files.Count, "Should find 7 test.txt files after excluding bin, obj, and temp directories");
		Assert.IsFalse(files.Any(f => f.Contains("bin") || f.Contains("obj") || f.Contains("temp")),
			"Should not include files from excluded directories");
	}

	[TestMethod]
	public void FindFiles_WithBareDirectoryNameExclusions_KeepsFilesWhoseNamesContainThem()
	{
		// ktsu-dev/BlastMerge#79: "bin" and "obj" used to exclude Combine.cs and ObjectPool.cs.
		CreateFile(Path.Join("src", "Combine.cs"), "combine");
		CreateFile(Path.Join("src", "ObjectPool.cs"), "pool");
		CreateFile(Path.Join("src", "Plain.cs"), "plain");
		CreateFile(Path.Join("bin", "Gen.cs"), "gen");
		CreateFile(Path.Join("obj", "Gen2.cs"), "gen2");

		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles([], TestDirectory, "*.cs", ["bin", "obj"]);

		CollectionAssert.AreEquivalent(
			new[] { "Combine.cs", "ObjectPool.cs", "Plain.cs" },
			files.Select(Path.GetFileName).ToArray());
	}

	[TestMethod]
	[DataRow("app/[id]", "app/[id]")]
	[DataRow("app/[id]/*", "app/[id]")]
	[DataRow("[Bb]in/*", "Bin")]
	[DataRow("[Bb]in/", "Bin")]
	public void FindFiles_WithBracketedExclusion_ExcludesOnlyTheFolderItNames(string exclusion, string excludedFolder)
	{
		// ktsu-dev/BlastMerge#149: adding "/*" changed what the brackets meant.
		string[] folders = [Path.Join("app", "[id]"), Path.Join("app", "d"), Path.Join("app", "home"), "Bin"];
		foreach (string folder in folders)
		{
			CreateFile(Path.Join(folder, "page.tsx"), folder);
		}

		IReadOnlyCollection<string> files = FileFinder.FindFiles([TestDirectory], TestDirectory, "page.tsx", [exclusion], MockFileSystem, null);

		// Compared as relative folders, ignoring case, because a case-insensitive file system may
		// report a folder in a different case or form from the one it was created with.
		string[] expected = [.. folders
			.Select(folder => folder.Replace(Path.DirectorySeparatorChar, '/'))
			.Where(folder => !string.Equals(folder, excludedFolder, StringComparison.OrdinalIgnoreCase))
			.Order(StringComparer.OrdinalIgnoreCase)];
		string[] found = [.. files
			.Select(file => Path.GetRelativePath(TestDirectory, Path.GetDirectoryName(file)!).Replace(Path.DirectorySeparatorChar, '/'))
			.Order(StringComparer.OrdinalIgnoreCase)];
		Assert.IsTrue(
			expected.SequenceEqual(found, StringComparer.OrdinalIgnoreCase),
			$"'{exclusion}' should exclude only {excludedFolder}/. Found: {string.Join(", ", files)}");
	}

	[TestMethod]
	[DataRow("template-service", "temp*", "temp")]
	[DataRow("robin/repo", "bin", "bin")]
	[DataRow("bin/repo", "bin", "bin")]
	[DataRow("objective-c", "obj", "obj")]
	[DataRow("latest/repo", "test", "test")]
	[DataRow("temp/repo", "*/temp/*", "temp")]
	public void FindFiles_WithExclusionMatchingTheSearchRootOrAnAncestor_StillSearchesBelowIt(string rootPath, string exclusion, string excludedFolder)
	{
		// ktsu-dev/BlastMerge#72: a relative exclusion was matched against the absolute path, so one that matched
		// the search root's own name, or an ancestor's, excluded every file
		string root = Path.Join(TestDirectory, rootPath);
		CreateFile(Path.Join(rootPath, "src", "a.txt"), "kept");
		CreateFile(Path.Join(rootPath, "src", excludedFolder, "a.txt"), "excluded");

		IReadOnlyCollection<string> files = FileFinder.FindFiles([root], root, "a.txt", [exclusion], MockFileSystem, null);

		string[] found = [.. files.Select(file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'))];
		CollectionAssert.AreEqual(new[] { "src/a.txt" }, found,
			$"'{exclusion}' under '{rootPath}' should exclude only src/{excludedFolder}/. Found: {string.Join(", ", found)}");
	}

	[TestMethod]
	public void FindFiles_WithAbsoluteExclusion_StillMatchesTheWholePath()
	{
		// An absolute pattern names a place on disk, so it is still matched against the full path (#72)
		CreateFile(Path.Join("repo", "src", "a.txt"), "kept");
		CreateFile(Path.Join("repo", "gen", "a.txt"), "excluded");
		string root = Path.Join(TestDirectory, "repo");
		string absoluteExclusion = Path.Join(root, "gen").Replace(Path.DirectorySeparatorChar, '/');

		IReadOnlyCollection<string> files = FileFinder.FindFiles([root], root, "a.txt", [absoluteExclusion], MockFileSystem, null);

		string[] found = [.. files.Select(file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'))];
		CollectionAssert.AreEqual(new[] { "src/a.txt" }, found);
	}

	[TestMethod]
	public void FindFiles_WithWildcardExclusion_ExcludesMatchingPaths()
	{
		// Arrange
		IReadOnlyCollection<string> searchPaths = [];
		IReadOnlyCollection<string> exclusionPatterns = ["*node_modules*"];

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(searchPaths, TestDirectory, "test.txt", exclusionPatterns);

		// Assert
		Assert.AreEqual(9, files.Count, "Should find 9 test.txt files after excluding node_modules directory");
		Assert.IsFalse(files.Any(f => f.Contains("node_modules")), "Should not include files from node_modules directory");
	}

	[TestMethod]
	public void FindFiles_WithNonExistentSearchPath_SkipsNonExistentPaths()
	{
		// Arrange
		string existingPath = Path.Combine(TestDirectory, "SearchPath1");
		string nonExistentPath = Path.Combine(TestDirectory, "NonExistentPath");
		IReadOnlyCollection<string> searchPaths = [existingPath, nonExistentPath];
		IReadOnlyCollection<string> exclusionPatterns = [];

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(searchPaths, TestDirectory, "test.txt", exclusionPatterns);

		// Assert
		Assert.AreEqual(1, files.Count, "Should find 1 test.txt file from existing search path only");
		Assert.IsTrue(files.Any(f => f.Contains("SearchPath1")), "Should include files from existing search path");
	}

	[TestMethod]
	public void FindFiles_WithComplexExclusionPattern_ExcludesCorrectly()
	{
		// Arrange
		IReadOnlyCollection<string> searchPaths = [];
		IReadOnlyCollection<string> exclusionPatterns = ["*/Subdir1/*", "temp*"];

		// Act
		IReadOnlyCollection<string> files = _fileFinderAdapter.FindFiles(searchPaths, TestDirectory, "test.txt", exclusionPatterns);

		// Assert
		Assert.AreEqual(7, files.Count, $"Should find 7 test.txt files after excluding Subdir1 and temp directories. Actual count: {files.Count}");
		Assert.IsFalse(files.Any(f => f.Contains("Subdir1") || f.Contains("temp")),
			"Should not include files from Subdir1 or temp directories");
		Assert.IsTrue(files.Any(f => f.Contains("Subdir2")), "Should still include files from Subdir2");
	}

	[TestMethod]
	public void FindFiles_GlobstarPrefix_MatchesTheSameFilesAsThePlainPattern()
	{
		// Arrange
		IReadOnlyCollection<string> plain = FileFinder.FindFiles(TestDirectory, "test.txt", MockFileSystem, null);

		// Act
		IReadOnlyCollection<string> forwardSlash = FileFinder.FindFiles(TestDirectory, "**/test.txt", MockFileSystem, null);
		IReadOnlyCollection<string> backslash = FileFinder.FindFiles(TestDirectory, "**\\test.txt", MockFileSystem, null);

		// Assert
		Assert.AreEqual(10, plain.Count, "The plain pattern should find every test.txt");
		CollectionAssert.AreEquivalent(plain.ToList(), forwardSlash.ToList(), "A leading **/ should be ignored because the search is already recursive");
		CollectionAssert.AreEquivalent(plain.ToList(), backslash.ToList(), "A leading **\\ should be ignored because the search is already recursive");
	}

	[TestMethod]
	public void FindFiles_WithSearchPathsAndGlobstarPrefix_MatchesTheSameFilesAsThePlainPattern()
	{
		// Arrange
		IReadOnlyCollection<string> exclusionPatterns = [];
		IReadOnlyCollection<string> plain = FileFinder.FindFiles([], TestDirectory, "*.txt", exclusionPatterns, MockFileSystem, null);

		// Act
		IReadOnlyCollection<string> files = FileFinder.FindFiles([], TestDirectory, "**/*.txt", exclusionPatterns, MockFileSystem, null);

		// Assert
		Assert.AreNotEqual(0, plain.Count, "The plain pattern should find files");
		CollectionAssert.AreEquivalent(plain.ToList(), files.ToList(), "A leading **/ should be ignored because the search is already recursive");
	}

	[TestMethod]
	[DataRow("*.cs", "*.cs")]
	[DataRow("**/*.cs", "*.cs")]
	[DataRow("**\\*.cs", "*.cs")]
	[DataRow("**/**/*.cs", "*.cs")]
	[DataRow("src/*.cs", "src/*.cs")]
	public void NormalizePattern_StripsLeadingGlobstarOnly(string pattern, string expected) =>
		Assert.AreEqual(expected, FileFinder.NormalizePattern(pattern));

	[TestMethod]
	[DataRow("*.cs", true)]
	[DataRow(".gitignore", true)]
	[DataRow("**/*.cs", true)]
	[DataRow("src/*.cs", false)]
	[DataRow("src\\*.cs", false)]
	[DataRow("**/src/*.cs", false)]
	[DataRow("**/", false)]
	public void IsValidPattern_RejectsPatternsThatStillContainASeparator(string pattern, bool expected) =>
		Assert.AreEqual(expected, FileFinder.IsValidPattern(pattern));

	[TestMethod]
	public void FindFiles_WithExclusionsAndProgressAndGlobstarPrefix_MatchesTheSameFilesAsThePlainPattern()
	{
		// Arrange - this overload searches FileSystemProvider.Current, which the base class points at the mock
		IReadOnlyCollection<string> exclusionPatterns = [];
		IReadOnlyCollection<string> plain = FileFinder.FindFiles(TestDirectory, "test.txt", exclusionPatterns, progressCallback: null);

		// Act
		IReadOnlyCollection<string> files = FileFinder.FindFiles(TestDirectory, "**/test.txt", exclusionPatterns, progressCallback: null);

		// Assert
		Assert.AreNotEqual(0, plain.Count, "The plain pattern should find files");
		CollectionAssert.AreEquivalent(plain.ToList(), files.ToList(), "A leading **/ should be ignored because the search is already recursive");
	}
}
