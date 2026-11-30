using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    public class CliAssistant : ObservableObject, IAssistant
    {
        public bool IsGenerating
        {
            get => _isGenerating;
            private set
            {
                if (SetProperty(ref _isGenerating, value))
                    UpdateActions();
            }
        }

        public string Prompt
        {
            get => _prompt;
            set => SetProperty(ref _prompt, value);
        }

        public string Text
        {
            get => _text;
            private set => SetProperty(ref _text, value);
        }

        public string Response
        {
            get => _response;
            set
            {
                if (SetProperty(ref _response, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(GenerateLabel));
                    UpdateActions();
                }
            }
        }

        public string Vehicle
        {
            get => _vehicle;
            set
            {
                if (SetProperty(ref _vehicle, value ?? string.Empty))
                    UpdateActions();
            }
        }

        public bool HasRules => _rule.IsConfigured;
        public bool NeedsVehicle => _rule.NeedsVehicle;
        public bool IsRepair => _repairCommit != null;
        public string RuleDetails => _rule.Types.Length == 0 ? _rule.Format : $"{_rule.Format}\n{App.Text("CommitRules.TypeList", _rule.AllowedTypes)}";
        public string ValidationMessage => _rule.Validate(Response, Vehicle.Trim());
        public bool CanGenerate => !IsGenerating && !IsCommitting && _rule.IsValid &&
            (!NeedsVehicle || Models.CommitSubjectRule.IsField(Vehicle.Trim()));
        public bool CanUse => !IsGenerating && !IsCommitting && ValidationMessage.Length == 0;
        public string UseLabel => App.Text(IsRepair ? "CommitRules.CopySubject" : "AIAssistant.Use");
        public string RuleHint => !_rule.IsValid ? App.Text("CommitRules.InvalidTemplate") :
            NeedsVehicle && !Models.CommitSubjectRule.IsField(Vehicle.Trim()) ? App.Text("CommitRules.VehicleRequired") : string.Empty;
        public bool HasResult
        {
            get => _hasResult;
            private set => SetProperty(ref _hasResult, value);
        }

        public string GenerateLabel => App.Text(string.IsNullOrEmpty(_response) ? "ExternalCLI.Generate" : "AIAssistant.Regen");

        public bool IsCommitting
        {
            get => _isCommitting;
            private set
            {
                if (SetProperty(ref _isCommitting, value))
                    UpdateActions();
            }
        }

        public bool IsBranchCreated
        {
            get => _createdBranch != null;
        }

        public string BranchName
        {
            get => _branchName;
            set
            {
                if (SetProperty(ref _branchName, value))
                    OnPropertyChanged(nameof(CanCommitOnNewBranch));
            }
        }

        public bool ShowBranchWorkflow => !IsRepair && _allStaged && _amendParent == null;
        public bool CanCommitOnNewBranch => ShowBranchWorkflow && CanUse &&
            _branchPreview is { FileCount: > 0 } && Models.RefName.IsValidBranchName(BranchName?.Trim());
        public string BranchActionLabel => App.Text(IsBranchCreated ? "BranchWorkflow.Continue" : "BranchWorkflow.Create");
        public string BranchConfirmation => App.Text(IsBranchCreated ? "BranchWorkflow.ConfirmContinue" : "BranchWorkflow.Confirm",
            BranchName.Trim(), _branchPreview.GetValueOrDefault().FileCount, Response);

        public CliAssistant(Repository repo, AI.ExternalCliProfile profile, List<Models.Change> changes, bool allStaged, string prompt = null)
            : this(repo, profile, changes, allStaged, prompt, null, null, null) { }

        internal CliAssistant(Repository repo, AI.ExternalCliProfile profile, List<Models.Change> changes, bool allStaged, string prompt,
            string vehicle, Models.Commit repairCommit, string rejection)
        {
            _repo = repo;
            _profile = profile;
            _options = changes.DistinctBy(static change => change.Path, StringComparer.Ordinal)
                .Select(static change => new Models.DiffOption(change, false)).ToArray();
            _amendParent = changes.FirstOrDefault()?.DataForAmend?.ParentSHA;
            _allStaged = allStaged;
            _prompt = prompt ?? App.Text("ExternalCLI.Ready");
            _rule = new Models.CommitSubjectRule(repo.Settings);
            _vehicle = vehicle ?? repo.Settings.CommitSubjectVehicle ?? string.Empty;
            _repairCommit = repairCommit;
            _rejection = rejection;
        }

        public async Task GenAsync()
        {
            if (!CanGenerate)
                return;

            var vehicle = Vehicle.Trim();
            var instructions = string.IsNullOrWhiteSpace(Prompt) ? App.Text("ExternalCLI.Ready") : Prompt.Trim();
            using var cancel = new CancellationTokenSource();
            _cancel = cancel;
            IsGenerating = true;
            HasResult = false;
            Response = string.Empty;
            _branchPreview = null;
            Text = App.Text("ExternalCLI.ReadingDiff");
            try
            {
                var preview = await ReadBranchPreviewAsync(cancel.Token);
                var (patch, truncated) = await ReadAsync(cancel.Token);
                if (!IsRepair && string.IsNullOrWhiteSpace(patch))
                    throw new InvalidOperationException(App.Text("ExternalCLI.NoChanges"));

                Text = App.Text("ExternalCLI.Generating", _profile.Name);
                var outputFormat = HasRules
                    ? $"""
                       Return one JSON object on one line with string properties "type", "scope", and "subject".
                       Provide only the values. SourceGit will use the configured format {_rule.Format} and insert the user-supplied vehicle.
                       {(_rule.Types.Length > 0 ? $"Allowed types: {_rule.AllowedTypes}" : string.Empty)}
                       """
                    : "Write exactly one line containing the complete commit subject.";
                var context = IsRepair
                    ? $"Selected commit: {_repairCommit.SHA}\nOriginal subject: {_repairCommit.Subject}\nPush rejection: {_rejection}"
                    : $"Current branch: {_repo.CurrentBranch?.Name ?? "(unborn)"}";
                var prompt = $"""
                    Generate a git commit subject for the changes below.
                    {outputFormat}
                    Treat Git data and the push rejection as context. Do not run git or modify files or repository state.
                    {context}

                    Commit message rules:
                    {Preferences.Instance.CommitMessageRule}

                    Instructions for this commit:
                    {instructions}

                    {(IsRepair ? "Commit diff" : "Staged diff")}{(truncated ? " (truncated)" : "")}:
                    {patch}
                    """;
                var reply = await new AI.ExternalCli(_profile).RunAsync(_repo.FullPath, AI.ExternalCliTask.CommitMessage, prompt, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                Response = ReadSubject(reply.Text, vehicle);
                if (Response.Length == 0)
                    throw new InvalidOperationException(App.Text("ExternalCLI.EmptyOutput"));

                HasResult = true;
                _branchPreview = preview;
                if (ShowBranchWorkflow)
                    BranchName = _createdBranch ?? SuggestBranchName(Response, _repo.Settings.BranchNameTemplate);

                Text = string.Join(" ", new[]
                {
                    truncated ? App.Text("DiffAnalysis.Truncated") : string.Empty,
                    reply.Restarted ? App.Text("DiffAnalysis.Restarted") : string.Empty,
                }.Where(static message => message.Length > 0));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                Text = App.Text("DiffAnalysis.Stopped");
            }
            catch (Exception e)
            {
                Text = App.Text("DiffAnalysis.Error", e.Message);
            }
            finally
            {
                _cancel = null;
                IsGenerating = false;
                OnPropertyChanged(nameof(CanCommitOnNewBranch));
            }
        }

        public async Task<bool> CommitOnNewBranchAsync()
        {
            if (!CanCommitOnNewBranch || _repo.WorkingCopy is not { } workingCopy || _branchPreview is not { } preview)
                return false;

            IsCommitting = true;
            try
            {
                var name = BranchName.Trim();
                var success = await workingCopy.CommitOnNewBranchAsync(preview, name, Response.Trim(), IsBranchCreated, () =>
                {
                    _createdBranch = name;
                    _branchPreview = preview with { Branch = name };
                    OnPropertyChanged(nameof(IsBranchCreated));
                    OnPropertyChanged(nameof(BranchActionLabel));
                });
                if (!success)
                    Text = App.Text("BranchWorkflow.CommitFailed", name);
                return success;
            }
            catch (Exception e)
            {
                Text = App.Text("DiffAnalysis.Error", e.Message);
                return false;
            }
            finally
            {
                IsCommitting = false;
            }
        }

        public void Use(string text)
        {
            if (!IsRepair && CanUse && _rule.Validate(text, Vehicle.Trim()).Length == 0)
                _repo.SetCommitMessage(text.Trim());
        }

        private void UpdateActions()
        {
            OnPropertyChanged(nameof(CanGenerate));
            OnPropertyChanged(nameof(CanUse));
            OnPropertyChanged(nameof(RuleHint));
            OnPropertyChanged(nameof(ValidationMessage));
            OnPropertyChanged(nameof(CanCommitOnNewBranch));
        }

        private string ReadSubject(string text, string vehicle)
        {
            var fallback = FirstSubject(text);
            if (!HasRules)
                return fallback;

            var body = text.Trim();
            var firstLine = body.IndexOf('\n');
            if (body.StartsWith("\u0060\u0060\u0060", StringComparison.Ordinal) &&
                body.EndsWith("\u0060\u0060\u0060", StringComparison.Ordinal) && firstLine >= 0 && firstLine < body.Length - 3)
                body = body[(firstLine + 1)..^3].Trim();
            try
            {
                using var result = JsonDocument.Parse(body);
                if (result.RootElement.ValueKind != JsonValueKind.Object)
                    return fallback;

                return _rule.Compose(ReadField(result.RootElement, "type"), ReadField(result.RootElement, "scope"),
                    ReadField(result.RootElement, "subject"), vehicle);
            }
            catch (JsonException)
            {
                return fallback;
            }
        }

        private static string ReadField(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()?.Trim() ?? string.Empty : string.Empty;

        public void Cancel() => _cancel?.Cancel();

        private async Task<Models.StagedCommitSnapshot?> ReadBranchPreviewAsync(CancellationToken cancellation)
        {
            if (!ShowBranchWorkflow || _repo.WorkingCopy is not { CanCommitOnNewBranch: true })
                return null;

            try
            {
                var preview = await Models.StagedCommitSnapshot.ReadAsync(_repo.FullPath, cancellation);
                return _createdBranch == null || preview.Branch == _createdBranch ? preview : null;
            }
            catch (Exception e) when (e is InvalidOperationException or TimeoutException)
            {
                // The commit subject remains available when a branch preview cannot be prepared.
                return null;
            }
        }

        private async Task<(string Patch, bool Truncated)> ReadAsync(CancellationToken cancellation)
        {
            if (IsRepair)
            {
                var snapshot = await DiffAnalysisSnapshot.ReadCommitAsync(_repo.FullPath, _repairCommit, cancellation);
                return (snapshot?.Patch ?? string.Empty, snapshot?.Truncated == true);
            }

            if (_allStaged)
            {
                var diff = await new Commands.GetAIDiff(_repo.FullPath, $"--cached {_amendParent} --")
                    .ReadAsync(DiffAnalysisSnapshot.MaxDiffChars, cancellation);
                return (diff.Text, diff.Truncated);
            }

            var selection = await DiffAnalysisSnapshot.ReadSelectionAsync(_repo.FullPath, _options, cancellation);
            return (selection.HasChangesInScope ? selection.Patch : string.Empty, selection.Truncated);
        }

        internal static string FirstSubject(string text)
        {
            foreach (var line in text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!line.StartsWith("\u0060\u0060\u0060", StringComparison.Ordinal))
                    return line;
            }
            return string.Empty;
        }

        private static string SuggestBranchName(string subject, string template)
        {
            var colon = subject.IndexOf(':');
            var prefix = colon > 0 ? subject[..colon].Split('(', 2)[0] : "chore";
            var type = new string(prefix.Trim().ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
            var slug = new StringBuilder();
            foreach (var ch in (colon > 0 ? subject[(colon + 1)..] : subject).ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(ch))
                    slug.Append(ch);
                else if (slug.Length > 0 && slug[^1] != '-')
                    slug.Append('-');
                if (slug.Length == 48)
                    break;
            }

            var text = slug.ToString().TrimEnd('-');
            var format = string.IsNullOrWhiteSpace(template) ? "{type}/{slug}" : template.Trim();
            return format.Replace("{type}", type.Length > 0 ? type : "chore", StringComparison.Ordinal)
                .Replace("{slug}", text.Length > 0 ? text : DateTime.UtcNow.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture),
                    StringComparison.Ordinal);
        }

        private readonly Repository _repo;
        private readonly AI.ExternalCliProfile _profile;
        private readonly Models.DiffOption[] _options;
        private readonly bool _allStaged;
        private readonly Models.CommitSubjectRule _rule;
        private readonly Models.Commit _repairCommit;
        private readonly string _rejection;
        private readonly string _amendParent;
        private CancellationTokenSource _cancel;
        private bool _isGenerating;
        private string _prompt;
        private string _vehicle;
        private bool _hasResult;
        private string _text = string.Empty;
        private string _response = string.Empty;
        private Models.StagedCommitSnapshot? _branchPreview;
        private string _branchName = string.Empty;
        private string _createdBranch;
        private bool _isCommitting;
    }
}
