// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.BlastMerge.Cli.Services.MenuHandlers;

using ktsu.BlastMerge.Cli.Models;
using ktsu.BlastMerge.Cli.Text;
using ktsu.BlastMerge.Services;

/// <summary>
/// Menu handler for iterative merge operations.
/// </summary>
/// <param name="applicationService">The application service.</param>
public class IterativeMergeMenuHandler(ApplicationService applicationService) : BaseMenuHandler(applicationService)
{
	/// <summary>
	/// Gets the name of this menu for navigation purposes.
	/// </summary>
	protected override string MenuName => MenuNames.IterativeMerge;

	/// <summary>
	/// Handles the iterative merge operation.
	/// </summary>
	public override void Handle()
	{
		ShowMenuTitle("Run Iterative Merge");

		string directory;
		string fileName;

		directory = AppDataHistoryInput.AskWithHistory("[cyan]Enter directory path[/]");
		if (string.IsNullOrWhiteSpace(directory))
		{
			ShowWarning(OperationCancelledMessage);
			GoBack();
			return;
		}

		fileName = AppDataHistoryInput.AskWithHistory("[cyan]Enter filename pattern[/]");
		if (string.IsNullOrWhiteSpace(fileName))
		{
			ShowWarning(OperationCancelledMessage);
			GoBack();
			return;
		}

		ApplicationService.RunIterativeMerge(directory, fileName);
		WaitForKeyPress();
		GoBack();
	}
}
