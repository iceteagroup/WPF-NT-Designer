// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Collections.ObjectModel;
using System.ComponentModel;

namespace CustomControls.Showcase;

/// <summary>A design-time view model for the IDE showcase page: the solution, the branch and the error list.</summary>
[Description("The IDE showcase's solution, branch and error list.")]
public class IdeShowcaseViewModel
{
    /// <summary>Gets or sets the solution name shown in the title bar and the toolbar.</summary>
    public string ProjectName { get; set; } = "WpfNtDemo";

    /// <summary>Gets or sets the current Git branch.</summary>
    public string Branch { get; set; } = "feature/data-binding";

    /// <summary>Gets or sets the file open in the editor.</summary>
    public string CurrentFile { get; set; } = "MainViewModel.cs";

    /// <summary>Gets or sets the caret position shown in the status bar.</summary>
    public string CaretPosition { get; set; } = "Ln 24, Col 52";

    /// <summary>Gets the number of errors.</summary>
    public int ErrorCount => Errors.Count(e => e.Severity == "Error");

    /// <summary>Gets the number of warnings.</summary>
    public int WarningCount => Errors.Count(e => e.Severity == "Warning");

    /// <summary>Gets the number of messages.</summary>
    public int MessageCount => Errors.Count(e => e.Severity == "Message");

    /// <summary>Gets the error list.</summary>
    public ObservableCollection<BuildError> Errors { get; } =
    [
        new() { Severity = "Error", Code = "CS0103", Description = "The name 'Status' does not exist in the current context", Project = "WpfNtDemo", File = "MainViewModel.cs", Line = 27 },
        new() { Severity = "Error", Code = "CS1061", Description = "'Customer' does not contain a definition for 'Email'", Project = "WpfNtDemo", File = "CustomerView.xaml.cs", Line = 41 },
        new() { Severity = "Warning", Code = "CS8618", Description = "Non-nullable property 'Name' must contain a non-null value when exiting constructor", Project = "WpfNtDemo.Core", File = "Customer.cs", Line = 12 },
        new() { Severity = "Message", Code = "IDE0290", Description = "Use primary constructor", Project = "WpfNtDemo", File = "MainViewModel.cs", Line = 13 },
    ];
}

/// <summary>A row of the error list.</summary>
public class BuildError
{
    /// <summary>Gets or sets the severity: Error, Warning or Message.</summary>
    public string Severity { get; set; } = "Error";

    /// <summary>Gets or sets the diagnostic code.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Gets or sets the message.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Gets or sets the project.</summary>
    public string Project { get; set; } = string.Empty;

    /// <summary>Gets or sets the file name.</summary>
    public string File { get; set; } = string.Empty;

    /// <summary>Gets or sets the line number.</summary>
    public int Line { get; set; }

    /// <summary>Gets the severity colour (a brush string) for the row's icon.</summary>
    public string SeverityColor => Severity switch { "Error" => "#E5534B", "Warning" => "#E0B341", _ => "#4D9BE6" };
}
