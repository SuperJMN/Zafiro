# Zafiro.UI

View-model building blocks for desktop and mobile applications, independent of
any UI framework: sections and navigation, an application shell, wizards,
stoppable and enhanced commands, and background jobs. Views for these live in
[Zafiro.Avalonia](https://github.com/SuperJMN/Zafiro.Avalonia).

```
dotnet add package Zafiro.UI
```

Targets `net8.0`. Built on ReactiveUI, ReactiveUI.Validation, DynamicData and
Microsoft.Extensions.DependencyInjection; depends on `Zafiro`,
`Zafiro.FileSystem.Core` and `Zafiro.FileSystem.Mutable`.

## Map

| Namespace | What is in it |
| --- | --- |
| `Zafiro.UI.Commands` | `StoppableCommand` (a command with `Start` and `Stop`), `EnhancedCommand` (a `ReactiveCommand` with a display `Text` and `Name`, with `Result`-aware factories). |
| `Zafiro.UI.Navigation` | `INavigator` (`Go`, `GoBack`, `GoBackTo`, `Content`), `AddSections` / `AddSectionsFromAttributes` for Microsoft DI. |
| `Zafiro.UI.Navigation.Sections` | `ISection`, `Section`, `SectionGroup`: the entries of an application's main menu. |
| `Zafiro.UI.Shell` | `IShell`, `Shell`, `AddZafiroShell`, and the `[Section]` attribute for declaring sections on view models. |
| `Zafiro.UI.Wizards.Slim` | `SlimWizard<T>` and its fluent `WizardBuilder`: typed, multi-page wizards whose pages pass values forward. |
| `Zafiro.UI.Jobs` | `Job`, `JobManager`, `ExecutionFactory`: long-running work with progress, start and stop. |
| `Zafiro.UI` | Shared contracts: `IFileSystemPicker`, `INotificationService`, `IBusy`, `Icon`… |

## Commands

```csharp
using CSharpFunctionalExtensions;
using Zafiro.UI.Commands;

// Start/Stop around an observable: Stop disposes the running subscription.
var animate = StoppableCommand.Create(
    () => Observable.Interval(TimeSpan.FromMilliseconds(50)).Do(_ => Step()),
    Maybe<IObservable<bool>>.None);
// bind animate.Start and animate.Stop to buttons

// A ReactiveCommand that returns Result, with a label for the view.
IEnhancedCommand<Result> save = EnhancedCommand.CreateWithResult(
    () => repository.Save(document), canExecute: isValid, text: "Save");
```

## Sections and navigation

```csharp
using Microsoft.Extensions.DependencyInjection;
using Zafiro.UI.Navigation;
using Zafiro.UI.Shell;

services.AddZafiroShell();
services.AddSections(sections => sections
    .AddSection<HomeViewModel>("home", "Home")
    .AddSection<SettingsViewModel>("settings", "Settings"));

// In a view model:
Result<Unit> result = await navigator.Go(() => new DetailsViewModel(item));
await navigator.GoBack();
```

Or declare sections where the view models are, and register a whole assembly:

```csharp
[Section("home", "fa-house", sortIndex: 0)]
public class HomeViewModel { }

services.AddSectionsFromAttributes(typeof(HomeViewModel).Assembly);
```

## Wizards

```csharp
using Zafiro.UI.Wizards.Slim.Builder;

var wizard = WizardBuilder
    .StartWith(() => new NamePage(), "Name")
    .Next(page => page.Name).Always()                       // or .WhenValid() for validatable pages
    .Then(name => new ConfirmPage(name), "Confirm")
    .Next((page, name) => new Account(name, page.Email)).Always()
    .WithCommitFinalStep();                                 // SlimWizard<Account>
```

## Jobs

```csharp
using Zafiro.UI.Jobs;
using Zafiro.UI.Jobs.Execution;
using Zafiro.UI.Jobs.Manager;

var progress = new BehaviorSubject<Progress>(NotStarted.Instance);
var execution = ExecutionFactory.From(async ct => await Export(progress, ct), progress, Maybe<IObservable<bool>>.None);

var manager = new JobManager();
manager.Add(new Job("export", "Export", new Icon(), Observable.Never(""), execution),
            new JobOptions { AutoStart = true, RemoveOnCompleted = true });
```

## What to expect

- **Maintained and tested:** commands, sections, navigation, shell and wizards
  (see `test/Zafiro.Tests/UI`). They are what Zafiro.Avalonia builds on.
- **Not yet tested:** jobs, `Zafiro.UI.Fields` and `Zafiro.UI.ObjectEditor`.
- **ReactiveUI is required.** Navigation uses `RxSchedulers.MainThreadScheduler`
  by default, so configure ReactiveUI for your UI framework before navigating.
- **Results everywhere.** Navigation returns `Task<Result<Unit>>`; a failure to
  create or show a view model is a failed result, not an exception.
