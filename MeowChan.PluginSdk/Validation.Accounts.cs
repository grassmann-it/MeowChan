namespace MeowChan.PluginSdk;

public static partial class SdkValidation
{
    private sealed partial class Checks
    {
        private void CheckAccount(SourceDescription source, BooruAccountDescriptor account, bool postSearch, string path)
        {
            EnumValue(account.Access, path + ".access");
            EnumValue(account.Scheme, path + ".scheme");
            const BooruAccountOperations known = BooruAccountOperations.Search | BooruAccountOperations.ReadPost | BooruAccountOperations.Watcher;
            if (!postSearch || (account.Operations & ~known) != 0)
                Add(path, "invalid_account", "Declare only supported post-search account operations.");
            if (account.HelpUri is { } help && (!help.IsAbsoluteUri || help.Scheme != Uri.UriSchemeHttps
                || !help.IsDefaultPort || help.UserInfo.Length != 0 || help.HostNameType != UriHostNameType.Dns))
                Add(path + ".helpUri", "invalid_uri", "Account help must use an HTTPS DNS origin.");
            if (account.Access == BooruAccountAccess.None)
            {
                if (account.Scheme != BooruAccountScheme.None || account.Fields?.Count != 0 || account.Operations != BooruAccountOperations.None)
                    Add(path, "invalid_account", "Anonymous accounts have no fields, scheme or operations.");
                return;
            }

            if (account.Scheme == BooruAccountScheme.None || account.Operations == BooruAccountOperations.None
                || account.HelpUri is null || account.Fields?.Count is not (> 0 and <= 3))
                Add(path, "invalid_account", "Account access requires a scheme, fields, operations and a help URL.");
            HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
            HashSet<BooruAccountFieldKind> kinds = [];
            HashSet<string> queryNames = new(StringComparer.OrdinalIgnoreCase);
            List(account.Fields, path + ".fields", (field, item) =>
            {
                if (field is null) { Add(item, "missing", "An account field is required."); return; }
                Identity(field.Id, item + ".id");
                EnumValue(field.Kind, item + ".kind");
                Text(field.Label, item + ".label", 128, required: true);
                if (!ids.Add(field.Id) || !kinds.Add(field.Kind))
                    Add(item, "duplicate_field", "Each account field ID and kind is unique.");
                if (field.Translations is { } labels)
                {
                    if (labels.Count > 32)
                        Add(item + ".translations", "too_large", "Too many account field translations.");
                    else foreach (var label in labels)
                    {
                        if (label.Key.Length is < 2 or > 24 || label.Key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                            Add(item + ".translations", "invalid_language", "Use a language tag.");
                        Text(label.Value, item + ".translations", 128, required: true);
                    }
                }
                if (account.Scheme == BooruAccountScheme.Query)
                {
                    if (field.QueryParameter is not { Length: > 0 and <= 32 } name
                        || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')
                        || !queryNames.Add(name)
                        || source.BooruProfile?.Endpoints?.Any(endpoint => endpoint?.Parameters?.Any(parameter =>
                            string.Equals(parameter?.Name, name, StringComparison.OrdinalIgnoreCase)) == true) == true)
                        Add(item + ".queryParameter", "invalid_parameter", "Declare a unique account-only query parameter.");
                }
                else if (field.QueryParameter is not null)
                    Add(item + ".queryParameter", "invalid_parameter", "Only Query uses account parameters.");
            }, 3);

            if (account.Fields?.Any(field => field is { Kind: BooruAccountFieldKind.ApiKey, Required: true }) != true
                || account.Scheme == BooruAccountScheme.Basic && (account.Fields.Count != 2
                    || !account.Fields.Any(field => field is { Kind: BooruAccountFieldKind.LoginName, Required: true })))
                Add(path + ".fields", "invalid_account", "Require an API key and, for Basic, exactly one required login name.");
        }
    }
}
