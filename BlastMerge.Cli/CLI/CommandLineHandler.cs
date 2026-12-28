// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Cli.CLI;

using System;
using System.Collections.Generic;
using System.Reflection;
using CommandLine;
using ktsu.BlastMerge.Contracts;

/// <summary>
/// Handles command line argument processing and delegates to appropriate operations.
/// </summary>
/// <param name="applicationService">The application service for processing operations.</param>
public class CommandLineHandler(IApplicationService applicationService) : ICommandLineHandler
{
	/// <summary>
	/// Processes command line arguments and executes the appropriate action.
	/// </summary>
	/// <param name="args">Command line arguments.</param>
	/// <returns>Exit code - 0 for success, 1 for error.</returns>
	public int ProcessCommandLineArguments(string[] args)
	{
		Ensure.NotNull(args);
		Ensure.NotNull(applicationService);

		try
		{
			// CommandLineParser's built-in --help/--version would answer the long forms itself, with
			// its own text and through the error path (exit 1), while -h/-v reach the declared options.
			// Turning them off sends both forms to ShowHelp/ShowVersion (ktsu-dev/BlastMerge#69).
			using Parser parser = new(with =>
			{
				with.HelpWriter = Console.Error;
				with.AutoHelp = false;
				with.AutoVersion = false;
			});
			return parser
				.ParseArguments<CommandLineOptions>(args)
				.MapResult(
					ExecuteCommand,
					HandleParsingErrors
				);
		}
		catch (InvalidOperationException ex)
		{
			Console.WriteLine($"Command parsing error: {ex.Message}");
			return 1;
		}
		catch (ArgumentException ex)
		{
			Console.WriteLine($"Invalid command argument: {ex.Message}");
			return 1;
		}
	}

	/// <summary>
	/// Executes the appropriate command based on the parsed options.
	/// </summary>
	/// <param name="options">The parsed command line options.</param>
	/// <returns>Exit code - 0 for success, 1 for error.</returns>
	private int ExecuteCommand(CommandLineOptions options)
	{
		Ensure.NotNull(options);

		try
		{
			// Handle version request
			if (options.ShowVersion)
			{
				ShowVersion();
				return 0;
			}

			// Handle help request
			if (options.ShowHelp)
			{
				ShowHelp();
				return 0;
			}

			// Handle list batches request
			if (options.ListBatches)
			{
				applicationService.ListBatches();
				return 0;
			}

			// Handle batch processing. A batch that is not found, or that has a failed pattern, exits 1
			// so a scheduled or CI run can tell (ktsu-dev/BlastMerge#70).
			if (!string.IsNullOrEmpty(options.BatchName) && !string.IsNullOrEmpty(options.Directory))
			{
				return applicationService.RunBatch(options.Directory, options.BatchName) ? 0 : 1;
			}

			// Handle direct file processing
			if (!string.IsNullOrEmpty(options.Directory) && !string.IsNullOrEmpty(options.FileName))
			{
				applicationService.ProcessFiles(options.Directory, options.FileName);
				return 0;
			}

			// A partial command must not fall through to the interactive menu: that ignores what the
			// user typed, and crashes where stdin is not a terminal (ktsu-dev/BlastMerge#84).
			if (!string.IsNullOrEmpty(options.BatchName))
			{
				return ReportUsageError($"-b \"{options.BatchName}\" needs a directory to run the batch in: blastmerge <directory> -b <batch>");
			}

			if (!string.IsNullOrEmpty(options.Directory))
			{
				return ReportUsageError($"\"{options.Directory}\" needs a filename or a batch: blastmerge <directory> <filename>, or blastmerge <directory> -b <batch>");
			}

			// No operand or option given - start interactive mode
			applicationService.StartInteractiveMode();
			return 0;
		}
		catch (DirectoryNotFoundException ex)
		{
			Console.WriteLine($"Directory not found: {ex.Message}");
			return 1;
		}
		catch (UnauthorizedAccessException ex)
		{
			Console.WriteLine($"Access denied: {ex.Message}");
			return 1;
		}
		catch (IOException ex)
		{
			// Includes FileNotFoundException, so no I/O failure escapes as an unhandled exception
			// with a stack trace (ktsu-dev/BlastMerge#98)
			Console.WriteLine($"I/O error: {ex.Message}");
			return 1;
		}
		catch (ArgumentException ex)
		{
			Console.WriteLine($"Invalid parameter: {ex.Message}");
			return 1;
		}
		catch (InvalidOperationException ex)
		{
			Console.WriteLine($"Command execution error: {ex.Message}");
			return 1;
		}
	}

	/// <summary>
	/// Reports an incomplete command on standard error, with a pointer to the help.
	/// </summary>
	/// <param name="message">What is missing from the command.</param>
	/// <returns>Exit code 1.</returns>
	private static int ReportUsageError(string message)
	{
		Console.Error.WriteLine($"Missing argument: {message}");
		Console.Error.WriteLine("Run blastmerge -h for usage, or blastmerge with no arguments for the interactive menu.");
		return 1;
	}

	/// <summary>
	/// Handles command line parsing errors.
	/// </summary>
	/// <param name="errors">The parsing errors.</param>
	/// <returns>Exit code indicating error.</returns>
	private static int HandleParsingErrors(IEnumerable<Error> errors)
	{
		Ensure.NotNull(errors);
		return 1;
	}

	/// <summary>
	/// Shows version information.
	/// </summary>
	private static void ShowVersion()
	{
		Assembly assembly = Assembly.GetExecutingAssembly();
		string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
			?? assembly.GetName().Version?.ToString()
			?? "Unknown";
		Console.WriteLine($"BlastMerge v{version}");
	}

	/// <summary>
	/// Shows help information.
	/// </summary>
	private static void ShowHelp()
	{
		Console.WriteLine("BlastMerge - Cross-Repository File Synchronization Tool");
		Console.WriteLine();
		Console.WriteLine("Intelligent iterative merging for multiple file versions across repositories.");
		Console.WriteLine("Automatically discovers, groups, and merges files using similarity-based progression.");
		Console.WriteLine();
		Console.WriteLine("Usage:");
		Console.WriteLine("  blastmerge                              Start interactive mode (recommended)");
		Console.WriteLine("  blastmerge <directory> <filename>       Process files directly");
		Console.WriteLine("  blastmerge <directory> -b <batch>       Run batch configuration");
		Console.WriteLine("  blastmerge -l                           List batch configurations");
		Console.WriteLine("  blastmerge -v                           Show version");
		Console.WriteLine("  blastmerge -h                           Show this help");
		Console.WriteLine();
		Console.WriteLine("Examples:");
		Console.WriteLine("  blastmerge                              Launch interactive menu");
		Console.WriteLine("  blastmerge C:\\Projects README.md        Find and merge all README.md files");
		Console.WriteLine("  blastmerge C:\\Repos -b \"Config Files\"   Run saved batch configuration");
	}
}
