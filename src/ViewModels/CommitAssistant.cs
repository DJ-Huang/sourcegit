using System;
using System.Collections.Generic;
using System.Linq;

using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    public class CommitAssistant : ObservableObject
    {
        public List<AI.Service> ApiServices { get; }
        public AI.ExternalCliProfile[] CliServices { get; }
        public bool HasApiServices => ApiServices.Count > 0;
        public bool HasCliServices => CliServices.Length > 0;
        public bool HasApiChoice => HasApiServices && (HasCliServices || ApiServices.Count > 1);
        public bool HasApiSelection => _selectedApiService != null;
        public bool IsRepair => RepairCommits.Count > 0;
        public List<Models.Commit> RepairCommits { get; }
        public string RejectionDetails { get; }
        public bool NeedsRepairSelection => IsRepair && SelectedRepairCommit == null;

        public Models.Commit SelectedRepairCommit
        {
            get => _repairCommit;
            set
            {
                if (SetProperty(ref _repairCommit, value))
                {
                    RefreshCli();
                    OnPropertyChanged(nameof(NeedsRepairSelection));
                }
            }
        }

        public AIAssistant Api
        {
            get => _api;
            private set => SetProperty(ref _api, value);
        }

        public CliAssistant Cli
        {
            get => _cli;
            private set => SetProperty(ref _cli, value);
        }

        public int SelectedTab
        {
            get => _selectedTab;
            set
            {
                if (SetProperty(ref _selectedTab, value))
                    StartApiIfNeeded();
            }
        }

        public AI.Service SelectedApiService
        {
            get => _selectedApiService;
            set
            {
                if (!SetProperty(ref _selectedApiService, value))
                    return;

                Api?.Cancel();
                Api = null;
                OnPropertyChanged(nameof(HasApiSelection));
                StartApiIfNeeded();
            }
        }

        public AI.ExternalCliProfile SelectedCliService
        {
            get => _selectedCliService;
            set
            {
                if (!SetProperty(ref _selectedCliService, value))
                    return;

                RefreshCli();
            }
        }

        public bool HasCliSelection => Cli != null;

        private void RefreshCli()
        {
            Cli?.Cancel();
            Cli = _selectedCliService == null || NeedsRepairSelection ? null :
                new CliAssistant(_repo, _selectedCliService, _changes, _allStaged, Cli?.Prompt, Cli?.Vehicle, _repairCommit, RejectionDetails);
            OnPropertyChanged(nameof(HasCliSelection));
        }

        internal static AI.ExternalCliProfile[] AvailableCliProfiles() =>
            AI.ExternalCliProfile.Available().Where(static profile => profile.CanGenerateCommit).ToArray();

        public CommitAssistant(Repository repo, List<Models.Change> changes, AI.Service selected = null, bool allStaged = false)
            : this(repo, changes, selected, allStaged, [], null) { }

        internal CommitAssistant(Repository repo, List<Models.Commit> repairCommits, string rejection)
            : this(repo, [], null, false, repairCommits, rejection) { }

        private CommitAssistant(Repository repo, List<Models.Change> changes, AI.Service selected, bool allStaged,
            List<Models.Commit> repairCommits, string rejection)
        {
            RepairCommits = repairCommits;
            RejectionDetails = rejection;
            _repairCommit = repairCommits.Count == 1 ? repairCommits[0] : null;
            _repo = repo;
            _changes = [.. changes];
            _allStaged = allStaged;
            ApiServices = IsRepair ? [] : repo.GetPreferredOpenAIServices();
            CliServices = AvailableCliProfiles();
            _selectedApiService = selected ?? (ApiServices.Count == 1 ? ApiServices[0] : null);
            SelectedCliService = Array.Find(CliServices, profile => profile.Id == repo.Settings.PreferredExternalCli) ?? CliServices.FirstOrDefault();
            _selectedTab = !HasApiServices && HasCliServices ? 1 : 0;
        }

        public void Open()
        {
            _opened = true;
            if (IsRepair && Cli is { CanGenerate: true })
                _ = Cli.GenAsync();
            else
                StartApiIfNeeded();
        }

        public void Close()
        {
            _opened = false;
            Api?.Cancel();
            Cli?.Cancel();
        }

        private void StartApiIfNeeded()
        {
            if (!_opened || _selectedTab != 0 || !HasApiSelection || Api != null)
                return;

            Api = new AIAssistant(_repo, _selectedApiService, _changes);
            _ = Api.GenAsync();
        }

        private readonly Repository _repo;
        private readonly List<Models.Change> _changes;
        private readonly bool _allStaged;
        private bool _opened;
        private int _selectedTab;
        private AI.Service _selectedApiService;
        private AI.ExternalCliProfile _selectedCliService;
        private Models.Commit _repairCommit;
        private AIAssistant _api;
        private CliAssistant _cli;
    }
}
