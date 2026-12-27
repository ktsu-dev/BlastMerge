// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Services;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Abstractions;
using System.Linq;

/// <summary>
/// Finds files matching a specific name in a directory hierarchy
/// </summary>
public static class FileFinder
{
	/// <summary>
	/// The leading globstar prefixes that <see cref="NormalizePattern"/> strips from a pattern.
	/// </summary>
	private static readonly string[] GlobstarPrefixes = ["**/", "**\\"];

	/// <summary>
	/// Normalises a file pattern before it is matched against file names.
	/// </summary>
	/// <remarks>
	/// The search is already recursive, so a leading <c>**/</c> (or <c>**\</c>) adds nothing, but
	/// <see cref="Directory.GetFiles(string, string)"/> has no globstar support and would treat it as a
	/// literal subdirectory named <c>**</c>, silently matching no files. The prefix is stripped instead.
	/// </remarks>
	/// <param name="pattern">The pattern to normalise</param>
	/// <returns>The pattern without any leading globstar prefix</returns>
	public static string NormalizePattern(string pattern)
	{
		Ensure.NotNull(pattern);

		string normalized = pattern;
		while (GlobstarPrefixes.Any(prefix => normalized.StartsWith(prefix, StringComparison.Ordinal)))
		{
			normalized = normalized[3..];
		}

		return normalized;
	}

	/// <summary>
	/// Determines whether a pattern can be matched against file names once it has been normalised.
	/// </summary>
	/// <remarks>
	/// Patterns match file names only. A pattern that still contains a directory separator after
	/// <see cref="NormalizePattern"/>, such as <c>src/*.cs</c>, can never match anything.
	/// </remarks>
	/// <param name="pattern">The pattern to check</param>
	/// <returns>True if the normalised pattern contains no directory separator</returns>
	public static bool IsValidPattern(string pattern)
	{
		string normalized = NormalizePattern(pattern);
		return normalized.Length > 0 && normalized.IndexOfAny(['/', '\\']) < 0;
	}

	/// <summary>
	/// Recursively finds all files with the specified filename
	/// </summary>
	/// <param name="rootDirectory">The root directory to search from</param>
	/// <param name="fileName">The filename to search for</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>A list of full file paths</returns>
	public static IReadOnlyCollection<string> FindFiles(string rootDirectory, string fileName, IFileSystem? fileSystem = null) =>
		FindFiles(rootDirectory, fileName, fileSystem, null);

	/// <summary>
	/// Recursively finds all files with the specified filename with progress reporting
	/// </summary>
	/// <param name="rootDirectory">The root directory to search from</param>
	/// <param name="fileName">The filename to search for</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to FileSystemProvider.Current)</param>
	/// <param name="progressCallback">Optional callback to report discovered file paths</param>
	/// <returns>A list of full file paths</returns>
	public static IReadOnlyCollection<string> FindFiles(string rootDirectory, string fileName, IFileSystem? fileSystem = null, Action<string>? progressCallback = null)
	{
		fileSystem ??= FileSystemProvider.Current;
		fileName = NormalizePattern(fileName);
		List<string> result = [];

		try
		{
			// Search in current directory
			string[] filesInCurrentDir = fileSystem.Directory.GetFiles(rootDirectory, fileName, SearchOption.TopDirectoryOnly);
			foreach (string file in filesInCurrentDir)
			{
				result.Add(file);
				progressCallback?.Invoke(file);
			}

			// Search in subdirectories
			foreach (string directory in fileSystem.Directory.GetDirectories(rootDirectory).Where(dir => !IsVersionControlMetadata(dir) && !IsLinkedDirectory(dir, fileSystem) && !IsGitSubmodule(dir, fileSystem)))
			{
				try
				{
					IReadOnlyCollection<string> filesInSubDir = FindFiles(directory, fileName, fileSystem, progressCallback);
					result.AddRange(filesInSubDir);
				}
				catch (UnauthorizedAccessException)
				{
					// Skip directories we don't have access to
				}
				catch (DirectoryNotFoundException)
				{
					// Skip directories that may have been deleted during enumeration
				}
			}
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
		{
			// Log or handle exception as needed
		}

		return new ReadOnlyCollection<string>(result);
	}

	/// <summary>
	/// Finds all files matching the specified filename across multiple search paths with exclusion support
	/// </summary>
	/// <param name="searchPaths">The search paths (directories) to search from. If empty, uses rootDirectory.</param>
	/// <param name="rootDirectory">The fallback root directory to search from if searchPaths is empty</param>
	/// <param name="fileName">The filename to search for</param>
	/// <param name="pathExclusionPatterns">Path patterns to exclude from the search</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>A list of full file paths</returns>
	public static IReadOnlyCollection<string> FindFiles(
		IReadOnlyCollection<string> searchPaths,
		string rootDirectory,
		string fileName,
		IReadOnlyCollection<string> pathExclusionPatterns,
		IFileSystem? fileSystem = null) =>
		FindFiles(searchPaths, rootDirectory, fileName, pathExclusionPatterns, fileSystem, null);

	/// <summary>
	/// Finds all files matching the specified filename across multiple search paths with exclusion support and progress reporting
	/// </summary>
	/// <param name="searchPaths">The search paths (directories) to search from. If empty, uses rootDirectory.</param>
	/// <param name="rootDirectory">The fallback root directory to search from if searchPaths is empty</param>
	/// <param name="fileName">The filename to search for</param>
	/// <param name="pathExclusionPatterns">Path patterns to exclude from the search</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to FileSystemProvider.Current)</param>
	/// <param name="progressCallback">Optional callback to report discovered file paths</param>
	/// <returns>A list of full file paths</returns>
	public static IReadOnlyCollection<string> FindFiles(
		IReadOnlyCollection<string> searchPaths,
		string rootDirectory,
		string fileName,
		IReadOnlyCollection<string> pathExclusionPatterns,
		IFileSystem? fileSystem = null,
		Action<string>? progressCallback = null)
	{
		Ensure.NotNull(searchPaths);
		Ensure.NotNull(rootDirectory);
		Ensure.NotNull(fileName);
		Ensure.NotNull(pathExclusionPatterns);

		fileSystem ??= FileSystemProvider.Current;
		fileName = NormalizePattern(fileName);
		List<string> result = [];

		// Use search paths if provided, otherwise use the root directory
		IEnumerable<string> directoriesToSearch = searchPaths.Count > 0
			? ResolveSearchPaths(searchPaths, rootDirectory, fileSystem)
			: [rootDirectory];

		// Overlapping search paths find the same file more than once, and under a different spelling when the
		// paths are written differently, so files are told apart by their full path
		result.AddRange(PathIdentity.DistinctFiles(
			directoriesToSearch
				.Where(fileSystem.Directory.Exists)
				.SelectMany(searchPath => FindFilesWithExclusions(searchPath, searchPath, fileName, pathExclusionPatterns, fileSystem, progressCallback)),
			fileSystem));

		return result.AsReadOnly();
	}

	/// <summary>
	/// Resolves a batch's search paths to full paths. A relative search path is taken relative to
	/// <paramref name="rootDirectory"/>, the directory the batch was run against, so the files a batch
	/// finds do not depend on the directory blastmerge was launched from.
	/// </summary>
	/// <param name="searchPaths">The search paths, absolute or relative.</param>
	/// <param name="rootDirectory">The directory relative search paths are resolved against.</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to FileSystemProvider.Current)</param>
	/// <returns>The search paths as full paths, in the order given.</returns>
	public static IReadOnlyList<string> ResolveSearchPaths(
		IReadOnlyCollection<string> searchPaths,
		string rootDirectory,
		IFileSystem? fileSystem = null)
	{
		Ensure.NotNull(searchPaths);
		Ensure.NotNull(rootDirectory);

		fileSystem ??= FileSystemProvider.Current;
		string root = fileSystem.Path.GetFullPath(rootDirectory);

		// Path.Combine returns the second path unchanged when it is rooted, so absolute paths pass through
		return [.. searchPaths.Select(searchPath => fileSystem.Path.GetFullPath(fileSystem.Path.Combine(root, searchPath)))];
	}

	/// <summary>
	/// Recursively finds all files with the specified filename, applying exclusion patterns with progress reporting
	/// </summary>
	/// <param name="rootDirectory">The root directory to search from</param>
	/// <param name="fileName">The filename to search for</param>
	/// <param name="pathExclusionPatterns">Path patterns to exclude from the search</param>
	/// <param name="progressCallback">Optional callback to report discovered file paths</param>
	/// <returns>A list of full file paths</returns>
	public static IReadOnlyCollection<string> FindFiles(
		string rootDirectory,
		string fileName,
		IReadOnlyCollection<string> pathExclusionPatterns,
		Action<string>? progressCallback) =>
		FindFilesWithExclusions(rootDirectory, rootDirectory, NormalizePattern(fileName), pathExclusionPatterns, FileSystemProvider.Current, progressCallback);

	/// <summary>
	/// Recursively finds all files with the specified filename, applying exclusion patterns with progress reporting
	/// </summary>
	/// <param name="searchRoot">The search path the search started from. Relative exclusion patterns are matched
	/// against paths below it, never against the directories above it or the search path itself (#72).</param>
	/// <param name="rootDirectory">The directory to search from</param>
	/// <param name="fileName">The filename to search for</param>
	/// <param name="pathExclusionPatterns">Path patterns to exclude from the search</param>
	/// <param name="fileSystem">File system abstraction</param>
	/// <param name="progressCallback">Optional callback to report discovered file paths</param>
	/// <returns>A list of full file paths</returns>
	private static ReadOnlyCollection<string> FindFilesWithExclusions(
		string searchRoot,
		string rootDirectory,
		string fileName,
		IReadOnlyCollection<string> pathExclusionPatterns,
		IFileSystem fileSystem,
		Action<string>? progressCallback)
	{
		List<string> result = [];

		try
		{
			// Check if this directory should be excluded
			if (ShouldExcludePath(searchRoot, rootDirectory, pathExclusionPatterns))
			{
				return new ReadOnlyCollection<string>(result);
			}

			ProcessCurrentDirectory(searchRoot, rootDirectory, fileName, pathExclusionPatterns, fileSystem, progressCallback, result);
			ProcessSubdirectories(searchRoot, rootDirectory, fileName, pathExclusionPatterns, fileSystem, progressCallback, result);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
		{
			// Log or handle exception as needed
		}

		return result.AsReadOnly();
	}

	/// <summary>
	/// Processes files in the current directory
	/// </summary>
	private static void ProcessCurrentDirectory(
		string searchRoot,
		string rootDirectory,
		string fileName,
		IReadOnlyCollection<string> pathExclusionPatterns,
		IFileSystem fileSystem,
		Action<string>? progressCallback,
		List<string> result)
	{
		string[] filesInCurrentDir = fileSystem.Directory.GetFiles(rootDirectory, fileName, SearchOption.TopDirectoryOnly);

		foreach (string file in filesInCurrentDir.Where(file => !ShouldExcludePath(searchRoot, file, pathExclusionPatterns)))
		{
			result.Add(file);
			progressCallback?.Invoke(file);
		}
	}

	/// <summary>
	/// Processes subdirectories recursively
	/// </summary>
	private static void ProcessSubdirectories(
		string searchRoot,
		string rootDirectory,
		string fileName,
		IReadOnlyCollection<string> pathExclusionPatterns,
		IFileSystem fileSystem,
		Action<string>? progressCallback,
		List<string> result)
	{
		foreach (string directory in fileSystem.Directory.GetDirectories(rootDirectory).Where(dir => !ShouldSkipDirectory(searchRoot, dir, pathExclusionPatterns, fileSystem)))
		{
			try
			{
				ReadOnlyCollection<string> filesInSubDir = FindFilesWithExclusions(searchRoot, directory, fileName, pathExclusionPatterns, fileSystem, progressCallback);
				result.AddRange(filesInSubDir);
			}
			catch (UnauthorizedAccessException)
			{
				// Skip directories we don't have access to
			}
			catch (DirectoryNotFoundException)
			{
				// Skip directories that may have been deleted during enumeration
			}
		}
	}

	/// <summary>
	/// Determines if a directory should be skipped
	/// </summary>
	private static bool ShouldSkipDirectory(string searchRoot, string directory, IReadOnlyCollection<string> pathExclusionPatterns, IFileSystem fileSystem) =>
		IsVersionControlMetadata(directory) || IsLinkedDirectory(directory, fileSystem) || IsGitSubmodule(directory, fileSystem) || ShouldExcludePath(searchRoot, directory, pathExclusionPatterns);

	/// <summary>
	/// Determines if a directory is a symbolic link or a junction. The search never follows one, as
	/// <c>git</c> and <c>rg</c> don't: a link back up the tree (a pnpm or yarn workspace's
	/// <c>node_modules</c>, or a <c>self -&gt; .</c> link) would otherwise list each file once per
	/// path through the cycle, or recurse until the OS gives up.
	/// </summary>
	/// <remarks>
	/// A link is a directory with a <c>LinkTarget</c>, which on net9.0 and net10.0 covers both
	/// symlinks and junctions. The reparse-point attribute alone is not enough: on Windows it also
	/// marks OneDrive Files On-Demand folders and VFS for Git / ProjFS checkouts, which hold real
	/// files and have no link target, and skipping them left whole subtrees out of every search (#189).
	/// </remarks>
	/// <param name="directoryPath">The directory path to check</param>
	/// <param name="fileSystem">File system abstraction</param>
	/// <returns>True if the directory is a link, false otherwise</returns>
	private static bool IsLinkedDirectory(string directoryPath, IFileSystem fileSystem)
	{
		try
		{
			IDirectoryInfo directory = fileSystem.DirectoryInfo.New(directoryPath);
			return directory.LinkTarget is not null;
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException
								or DirectoryNotFoundException
								or IOException
								or ArgumentException
								or NotSupportedException)
		{
			// A directory whose link state can't be read is searched as before
			return false;
		}
	}

	/// <summary>
	/// Names of the directories version control keeps its own metadata in. Their files (a
	/// repository's <c>config</c>, <c>HEAD</c>, <c>description</c>, hook samples) are never content
	/// to sync between repositories, so the search never enters them.
	/// </summary>
	private static readonly string[] VersionControlMetadataDirectoryNames = [".git", ".hg", ".svn", ".bzr"];

	/// <summary>
	/// Determines if a directory is version control metadata, such as a repository's <c>.git</c>
	/// directory. A <c>.git</c> file marks a submodule or worktree and is not affected.
	/// </summary>
	/// <param name="directoryPath">The directory path to check</param>
	/// <returns>True if the directory holds version control metadata, false otherwise</returns>
	internal static bool IsVersionControlMetadata(string directoryPath)
	{
		string name = Path.GetFileName(directoryPath.TrimEnd('/', '\\'));
		return VersionControlMetadataDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase);
	}

	/// <summary>
	/// Determines if a path should be excluded based on exclusion patterns
	/// </summary>
	/// <remarks>
	/// A relative pattern is matched against the path below the search root it was found under, so where the
	/// search root sits on disk can't exclude it: <c>temp*</c> under <c>~/work/template-service</c>, or <c>bin</c>
	/// under <c>/home/robin/repo</c>, used to exclude every file (#72). An absolute pattern still names the
	/// whole path it was written as.
	/// </remarks>
	/// <param name="searchRoot">The search path the path was found under</param>
	/// <param name="path">The path to check</param>
	/// <param name="exclusionPatterns">The exclusion patterns to match against</param>
	/// <returns>True if the path should be excluded, false otherwise</returns>
	private static bool ShouldExcludePath(string searchRoot, string path, IReadOnlyCollection<string> exclusionPatterns)
	{
		string fullPath = Path.GetFullPath(path);
		string relativePath = Path.GetRelativePath(Path.GetFullPath(searchRoot), fullPath);
		if (relativePath == "." || relativePath == ".." || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
		{
			// The search root itself, or (never expected) a path outside it, has no part below the root
			relativePath = string.Empty;
		}

		return PathExclusionMatcher.IsExcluded(
			ToMatcherPath(fullPath),
			relativePath.Length == 0 ? null : ToMatcherPath(relativePath),
			exclusionPatterns);
	}

	/// <summary>
	/// Converts a path to the form <see cref="PathExclusionMatcher"/> matches: rooted, with <c>/</c> as its separator.
	/// A relative path is rooted at <c>/</c>.
	/// </summary>
	/// <param name="path">A full path, or a path relative to a search root</param>
	/// <returns>The path in matcher form</returns>
	private static string ToMatcherPath(string path)
	{
		string normalized = path.Replace(Path.DirectorySeparatorChar, '/');
		return Path.IsPathRooted(path) ? normalized : "/" + normalized;
	}

	/// <summary>
	/// Determines if a directory is a git submodule
	/// </summary>
	/// <param name="directoryPath">The directory path to check</param>
	/// <param name="fileSystem">File system abstraction (optional, defaults to real filesystem)</param>
	/// <returns>True if the directory is a git submodule, false otherwise</returns>
	/// <remarks>
	/// A submodule and a linked worktree (<c>git worktree add</c>) both have a <c>.git</c> file rather
	/// than a directory. A worktree is a full checkout of its own, exactly the kind of copy the search
	/// is for, so it is told apart by the <c>gitdir:</c> line in that file and searched.
	/// </remarks>
	private static bool IsGitSubmodule(string directoryPath, IFileSystem? fileSystem = null)
	{
		fileSystem ??= new FileSystem();
		try
		{
			string gitPath = fileSystem.Path.Combine(directoryPath, ".git");

			// Git submodules have a .git file (not directory) that contains a reference
			// to the actual git directory location
			return fileSystem.File.Exists(gitPath)
				&& !fileSystem.Directory.Exists(gitPath)
				&& !IsLinkedWorktreeGitFile(gitPath, fileSystem);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException
								or DirectoryNotFoundException
								or IOException
								or ArgumentException
								or PathTooLongException)
		{
			// If we can't access the directory or path is invalid, assume it's not a submodule
			return false;
		}
	}

	/// <summary>
	/// Determines if a <c>.git</c> file belongs to a linked worktree. Its <c>gitdir:</c> line then names a
	/// directory under the main repository's <c>worktrees</c> directory (<c>…/.git/worktrees/name</c>),
	/// where a submodule's names one under <c>modules</c> (<c>…/.git/modules/name</c>).
	/// </summary>
	/// <param name="gitFilePath">The path of the <c>.git</c> file</param>
	/// <param name="fileSystem">File system abstraction</param>
	/// <returns>
	/// True for a linked worktree. False for a submodule, and for a file that can't be read or has no
	/// recognisable <c>gitdir:</c> line, which keeps such a directory skipped as before.
	/// </returns>
	internal static bool IsLinkedWorktreeGitFile(string gitFilePath, IFileSystem fileSystem)
	{
		string[] lines;
		try
		{
			lines = fileSystem.File.ReadAllLines(gitFilePath);
		}
		catch (Exception ex) when (ex is UnauthorizedAccessException
								or DirectoryNotFoundException
								or FileNotFoundException
								or IOException
								or ArgumentException
								or NotSupportedException)
		{
			return false;
		}

		const string prefix = "gitdir:";
		string? gitDir = lines
			.Select(static line => line.Trim())
			.FirstOrDefault(static line => line.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..]
			.Trim();
		if (string.IsNullOrEmpty(gitDir))
		{
			return false;
		}

		string[] segments = gitDir.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

		// …/worktrees/<name>, but not a submodule whose own name is "worktrees" (…/modules/worktrees/<name>)
		return segments.Length >= 2
			&& segments[^2] == "worktrees"
			&& (segments.Length < 3 || segments[^3] != "modules");
	}
}
