using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace SourceGit.Models
{
    internal sealed partial class CommitSubjectRule
    {
        public string Format { get; }
        public string[] Types { get; }
        public bool IsConfigured => Format.Length > 0;
        public bool IsValid => !IsConfigured || _pattern != null;
        public bool NeedsVehicle => Format.Contains("{vehicle}", StringComparison.Ordinal);
        public string AllowedTypes => string.Join(", ", Types);

        public CommitSubjectRule(RepositorySettings settings)
        {
            Format = (settings.CommitSubjectFormat ?? string.Empty).Trim();
            Types = (settings.CommitSubjectTypes ?? string.Empty).Split([',', ' ', '\r', '\n', '\t'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!IsConfigured)
                return;

            var names = Token().Matches(Format).Select(static match => match.Value).ToArray();
            var literals = Token().Replace(Format, string.Empty);
            if (Format.Length > 256 || Format.Any(char.IsControl) || literals.Contains('{') || literals.Contains('}') ||
                !names.Contains("{subject}") || names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
                (Types.Length > 0 && (!names.Contains("{type}") || Types.Any(static type => !IsField(type)))))
                return;

            _pattern = new Regex(@"\A" + string.Concat(Token().Split(Format).Select(static part => part switch
            {
                "{type}" => $"(?<type>{FieldPattern})",
                "{scope}" => $"(?<scope>{FieldPattern})",
                "{vehicle}" => $"(?<vehicle>{FieldPattern})",
                "{subject}" => @"(?<subject>[^\r\n]+)",
                _ => Regex.Escape(part),
            })) + @"\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
        }

        public string Validate(string title, string vehicle)
        {
            if (!IsValid)
                return App.Text("CommitRules.InvalidTemplate");
            if (NeedsVehicle && !IsField(vehicle))
                return App.Text("CommitRules.VehicleRequired");
            if (string.IsNullOrWhiteSpace(title) || title.Any(char.IsControl) ||
                !string.Equals(title, title.ReplaceLineEndings(" "), StringComparison.Ordinal))
                return App.Text("CommitRules.OneLineRequired");
            if (_pattern == null)
                return string.Empty;

            var match = _pattern.Match(title.Trim());
            if (!match.Success || string.IsNullOrWhiteSpace(match.Groups["subject"].Value) ||
                (NeedsVehicle && !string.Equals(match.Groups["vehicle"].Value, vehicle, StringComparison.Ordinal)))
                return App.Text("CommitRules.FormatMismatch", Format);
            if (Types.Length > 0 && !Types.Contains(match.Groups["type"].Value, StringComparer.Ordinal))
                return App.Text("CommitRules.TypeMismatch", AllowedTypes);
            return string.Empty;
        }

        public string Compose(string type, string scope, string subject, string vehicle) =>
            Token().Replace(Format, match => match.Value switch
            {
                "{type}" => type,
                "{scope}" => scope,
                "{vehicle}" => vehicle,
                _ => subject,
            });

        public static bool IsField(string value) => !string.IsNullOrEmpty(value) &&
            !value.Any(static ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '(' or ')' or ':' or '[' or ']' or '{' or '}');

        [GeneratedRegex(@"(\{(?:type|scope|vehicle|subject)\})", RegexOptions.CultureInvariant)]
        private static partial Regex Token();

        private const string FieldPattern = @"[^\s\p{Cc}():\[\]{}]+";
        private readonly Regex _pattern;
    }
}
