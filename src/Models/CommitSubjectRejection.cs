using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Models
{
    public sealed record CommitSubjectRejection(string Source, Remote Remote, string Branch, string Requirements)
    {
        internal static CommitSubjectRejection FromPushError(string error, string source, Remote remote, string branch)
        {
            if (!IsObjectId(source) || remote == null || string.IsNullOrEmpty(branch))
                return null;

            var messages = error.ReplaceLineEndings("\n").Split('\n')
                .Select(static line => line.Trim())
                .Where(static line => line.StartsWith("remote:", StringComparison.Ordinal))
                .Select(static line => line[7..].Trim())
                .Where(static line => line.StartsWith("GL-HOOK-ERR:", StringComparison.Ordinal) ||
                    line.StartsWith("GitLab:", StringComparison.Ordinal))
                .Select(static line => line[(line.IndexOf(':') + 1)..].Trim())
                .ToArray();
            if (!messages.Any(static line => line.Contains("commit message", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("commit subject", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("commit title", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("提交信息", StringComparison.Ordinal) || line.Contains("提交消息", StringComparison.Ordinal) ||
                line.Contains("提交标题", StringComparison.Ordinal)))
                return null;

            var requirements = string.Join("\n", messages);
            return new CommitSubjectRejection(source, remote, branch,
                requirements.Length <= 2048 ? requirements : requirements[..2048]);
        }

        internal async Task<List<Commit>> ReadCommitsAsync(string repo, CancellationToken cancellation)
        {
            var remoteTip = await ReadTargetTipAsync(repo, cancellation).ConfigureAwait(false);
            var exclude = remoteTip == null ? $"--not --remotes={Remote.Name.Quoted()}" : $"^{remoteTip}";
            var history = await new Commands.WorkflowGitRead(repo, $"log -n 51 --no-show-signature --format=%H%x00%P%x00%s {Source} {exclude} --")
                .ReadAsync(64 * 1024, cancellation).ConfigureAwait(false);
            var commits = new List<Commit>();
            foreach (var line in history.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split('\0', 3);
                if (fields.Length != 3 || !IsObjectId(fields[0]))
                    throw new InvalidOperationException(App.Text("CommitRules.PushedCommitsUnavailable"));
                var commit = new Commit { SHA = fields[0], Subject = fields[2] };
                commit.ParseParents(fields[1]);
                commits.Add(commit);
            }

            if (commits.Count == 0 || commits.Count > 50)
                throw new InvalidOperationException(App.Text("CommitRules.PushedCommitsUnavailable"));
            return commits;
        }

        private async Task<string> ReadTargetTipAsync(string repo, CancellationToken cancellation)
        {
            var address = await new Commands.WorkflowGitRead(repo, $"remote get-url --push --all -- {Remote.Name.Quoted()}")
                .ReadAsync(8192, cancellation).ConfigureAwait(false);
            var urls = address.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (urls.Length != 1)
                throw new InvalidOperationException(App.Text("CommitRules.PushedCommitsUnavailable"));

            var reference = $"refs/heads/{Branch}";
            var listing = await new Commands.WorkflowGitRead(repo, $"ls-remote --refs -- {urls[0].Quoted()} {reference.Quoted()}", Remote.PrivateSSHKey)
                .ReadAsync(4096, cancellation).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(listing.Text))
                return null;

            var fields = listing.Text.TrimEnd().Split('\t');
            if (fields.Length != 2 || fields[1] != reference || !IsObjectId(fields[0]))
                throw new InvalidOperationException(App.Text("CommitRules.PushedCommitsUnavailable"));
            return fields[0];
        }

        private static bool IsObjectId(string value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigit);
    }
}
