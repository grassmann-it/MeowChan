using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Plugins;

internal enum SourceWordingMaintenance { Unknown, MeowChan, ThirdParty }
internal enum SourceWordingMaturity { Stable, Beta, Experimental, Unclassified }

internal enum SourceBadgeKind { Type, Maintenance, Maturity, Status }

/// <summary>One fact of a source. <paramref name="Value"/> is the one-word value for the meta line; <paramref name="ChipText"/> is
/// what the list chip says, and the chip exists only when <paramref name="Deviates"/>. <paramref name="Warning"/> picks the warning tone.</summary>
internal sealed record SourceBadge(SourceBadgeKind Kind, string Value, string ChipText, bool Deviates, bool Warning,
    bool ShowInDetails = true);

/// <summary>Presentation-only wording. Maintenance, delivery and maturity are independent and grant no execution authority.</summary>
internal sealed record SourceWordingClassification(
    string SourceId, string SourceName, SourceWordingMaintenance Maintenance, SourceWordingMaturity Maturity,
    string? MaturityHintKey = null);

/// <summary>
/// Trusted host adapter input binding an exact build and complete description to a maintainer label.
/// A plugin ID, self-description, local filename or delivered-file observation alone cannot create it.
/// </summary>
internal sealed record SourceWordingMaintenanceEvidence(string PluginOwnerId, string SourceId,
    string ExecutionRevision, string DescriptionSha256, SourceWordingMaintenance Maintenance);

/// <summary>Trusted host adapter input for an explicit maturity classification; Stable and Beta are never inferred.</summary>
internal sealed record SourceWordingMaturityEvidence(string PluginOwnerId, string SourceId,
    string ExecutionRevision, string DescriptionSha256, SourceWordingMaturity Maturity,
    string? MaturityHintKey = null);

internal static class SourceWording
{
    private const string LegacyOperatorLabel = "Official ";

    internal static SourceWordingClassification Classify(PluginDescription plugin, SourceDescription source,
        string? executionRevision = null, IReadOnlyList<SourceWordingMaintenanceEvidence>? maintenanceEvidence = null,
        IReadOnlyList<SourceWordingMaturityEvidence>? maturityEvidence = null)
    {
        // The fingerprinted plugin, not a separately supplied detached copy, owns the rendered source.
        // A duplicate SourceId likewise makes source-bound evidence ambiguous even when the object references differ.
        if (string.IsNullOrWhiteSpace(source.SourceId) || string.IsNullOrWhiteSpace(source.Name) ||
            plugin.Sources.Count(item => ReferenceEquals(item, source)) != 1 ||
            plugin.Sources.Count(item => string.Equals(item.SourceId, source.SourceId, StringComparison.Ordinal)) != 1)
            return new(source.SourceId, source.Name, SourceWordingMaintenance.Unknown, SourceWordingMaturity.Unclassified);

        string descriptionSha256;
        try
        {
            descriptionSha256 = DescriptionFingerprint(plugin);
        }
        catch (JsonException)
        {
            // An unserializable description cannot bind evidence; do not invent a replacement hash.
            return new(source.SourceId, source.Name, SourceWordingMaintenance.Unknown, SourceWordingMaturity.Unclassified);
        }
        return Classify(plugin.PluginId, source.SourceId, source.Name, source.Maturity,
            executionRevision, descriptionSha256, maintenanceEvidence, maturityEvidence);
    }

    internal static SourceWordingClassification Classify(string? pluginOwnerId, string sourceId,
        string sourceName, SourceMaturity declaredMaturity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        return new(sourceId, sourceName, SourceWordingMaintenance.Unknown, DeclaredMaturity(declaredMaturity));
    }

    internal static SourceWordingClassification Classify(string? pluginOwnerId, string sourceId,
        string sourceName, SourceMaturity declaredMaturity, string? executionRevision, string descriptionSha256,
        IReadOnlyList<SourceWordingMaintenanceEvidence>? maintenanceEvidence,
        IReadOnlyList<SourceWordingMaturityEvidence>? maturityEvidence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptionSha256);

        SourceWordingMaintenance maintenance = SourceWordingMaintenance.Unknown;
        SourceWordingMaintenanceEvidence[] maintenanceMatches = (maintenanceEvidence ?? []).Where(evidence =>
            ExactBinding(evidence, pluginOwnerId, sourceId, executionRevision, descriptionSha256)).ToArray();
        if (maintenanceMatches.Length == 1 && maintenanceMatches[0].Maintenance is not SourceWordingMaintenance.Unknown)
            maintenance = maintenanceMatches[0].Maintenance;

        SourceWordingMaturity maturity = DeclaredMaturity(declaredMaturity);
        string? maturityHintKey = null;
        SourceWordingMaturityEvidence[] maturityMatches = (maturityEvidence ?? []).Where(evidence =>
            ExactBinding(evidence, pluginOwnerId, sourceId, executionRevision, descriptionSha256)).ToArray();
        if (maturityMatches.Length == 1)
        {
            maturity = maturityMatches[0].Maturity;
            maturityHintKey = string.IsNullOrWhiteSpace(maturityMatches[0].MaturityHintKey)
                ? null : maturityMatches[0].MaturityHintKey;
        }

        return new(sourceId, sourceName, maintenance, maturity, maturityHintKey);
    }

    internal static string Describe(SourceWordingClassification classification) =>
        classification.Maintenance == SourceWordingMaintenance.MeowChan &&
        classification.Maturity == SourceWordingMaturity.Experimental
            ? Texts.T("sources.tierClassification.meowchanExperimental")
            : Texts.T("sources.classification",
                Texts.T(MaintenanceKey(classification.Maintenance)), MaturityText(classification.Maturity));

    internal static string DescribeLabels(SourceWordingClassification classification) =>
        classification.Maintenance == SourceWordingMaintenance.MeowChan &&
        classification.Maturity == SourceWordingMaturity.Experimental
            ? Texts.T("sources.tier.meowchanExperimental")
            : Texts.T("sources.classificationCompact",
                Texts.T(MaintenanceKey(classification.Maintenance)), MaturityText(classification.Maturity));

    /// <summary>
    /// The four facts of a source as one-word values: type, maintenance, maturity, status, in that order.
    /// The Sources list shows a chip only where a source deviates from the norm (<see cref="SourceBadge.Deviates"/>);
    /// the detail view shows all known facts and leaves unclassified maturity unlabelled.
    /// Presentation only: none of this grants execution authority.
    /// </summary>
    internal static IReadOnlyList<SourceBadge> Badges(SourceWordingClassification? classification, bool isActive, bool isBuiltIn)
    {
        SourceWordingMaintenance maintenance = classification?.Maintenance ?? SourceWordingMaintenance.Unknown;
        SourceWordingMaturity maturity = classification?.Maturity ?? SourceWordingMaturity.Unclassified;
        bool unverified = maintenance is not (SourceWordingMaintenance.MeowChan or SourceWordingMaintenance.ThirdParty);
        string maintenanceValue = maintenance switch
        {
            SourceWordingMaintenance.MeowChan => Texts.T("sources.badge.maintenance.meowchan"),
            SourceWordingMaintenance.ThirdParty => Texts.T("sources.maintenance.thirdParty"),
            _ => Texts.T("sources.maintenance.unverifiedDetail")
        };
        string maturityValue = MaturityText(maturity);
        return Array.AsReadOnly(new[]
        {
            new SourceBadge(SourceBadgeKind.Type, Texts.T(isBuiltIn ? "sources.badge.type.builtin" : "sources.badge.type.plugin"),
                string.Empty, false, false),
            new SourceBadge(SourceBadgeKind.Maintenance, maintenanceValue,
                unverified ? Texts.T("sources.maintenance.unverified") : maintenanceValue, unverified, false),
            // Stable and Unclassified are the quiet cases; Beta and Experimental are neutral properties, never warnings.
            new SourceBadge(SourceBadgeKind.Maturity, maturityValue, maturityValue,
                maturity is SourceWordingMaturity.Beta or SourceWordingMaturity.Experimental, false,
                ShowInDetails: maturity != SourceWordingMaturity.Unclassified),
            new SourceBadge(SourceBadgeKind.Status, Texts.T(isActive ? "sources.badge.status.active" : "sources.badge.status.inactive"),
                Texts.T("sources.badge.status.inactive"), !isActive, false)
        });
    }

    /// <summary>The detail meta line shows type, maintenance, known maturity and status.</summary>
    internal static string DescribeMeta(IReadOnlyList<SourceBadge> badges)
    {
        string type = badges.Single(badge => badge.Kind == SourceBadgeKind.Type).Value;
        string maintenance = badges.Single(badge => badge.Kind == SourceBadgeKind.Maintenance).Value;
        SourceBadge maturity = badges.Single(badge => badge.Kind == SourceBadgeKind.Maturity);
        string status = badges.Single(badge => badge.Kind == SourceBadgeKind.Status).Value;
        return maturity.ShowInDetails
            ? Texts.T("sources.metaLine", type, maintenance, maturity.Value, status)
            : Texts.T("sources.metaLineWithoutMaturity", type, maintenance, status);
    }

    /// <summary>The maturity sort of the Sources list: stable first, then unclassified, beta, experimental last.</summary>
    internal static int MaturityRank(SourceWordingClassification? classification) => classification?.Maturity switch
    {
        SourceWordingMaturity.Stable => 0,
        SourceWordingMaturity.Beta => 2,
        SourceWordingMaturity.Experimental => 3,
        _ => 1
    };

    /// <summary>Single-source list status tag derived centrally from the verified maturity classification.</summary>
    internal static string RowStatusText(SourceWordingClassification? classification) => classification?.Maturity switch
    {
        SourceWordingMaturity.Experimental => MaturityText(SourceWordingMaturity.Experimental),
        SourceWordingMaturity.Beta => MaturityText(SourceWordingMaturity.Beta),
        _ => string.Empty
    };

    /// <summary>Plugin list status tag derived centrally across all sources of a plugin; Experimental takes precedence over Beta.</summary>
    internal static string PluginRowStatusText(IReadOnlyList<SourceWordingClassification> classifications)
    {
        if (classifications.Any(source => source.Maturity == SourceWordingMaturity.Experimental))
            return MaturityText(SourceWordingMaturity.Experimental);
        if (classifications.Any(source => source.Maturity == SourceWordingMaturity.Beta))
            return MaturityText(SourceWordingMaturity.Beta);
        return string.Empty;
    }

    /// <summary>Explanatory note shown beneath the Sources detail meta line for Beta and Experimental sources only.</summary>
    internal static string DetailNote(SourceWordingClassification? classification)
    {
        if (classification is null) return string.Empty;
        string? hint = string.IsNullOrWhiteSpace(classification.MaturityHintKey)
            ? null : ResolveText(classification.MaturityHintKey);
        return classification.Maturity switch
        {
            SourceWordingMaturity.Experimental => string.IsNullOrEmpty(hint)
                ? Texts.T("sources.experimentalNote")
                : Texts.T("sources.experimentalNote") + "\n" + hint,
            SourceWordingMaturity.Beta => string.IsNullOrEmpty(hint)
                ? ResolveText("sources.betaNote")
                : hint + "\n" + ResolveText("sources.betaNote"),
            _ => string.Empty
        };
    }

    /// <summary>Detail hint lines for a plugin's sources: detailed per-source tiers, specific Beta limit notes, and group notes.</summary>
    internal static IReadOnlyList<string> PluginDetailHints(IReadOnlyList<SourceWordingClassification> classifications)
    {
        if (classifications.Count == 0) return Array.Empty<string>();
        List<string> hints = DescribeDetailed(classifications)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        bool multiple = classifications.Count > 1;
        foreach (SourceWordingClassification source in classifications)
        {
            if (string.IsNullOrWhiteSpace(source.MaturityHintKey)) continue;
            string note = ResolveText(source.MaturityHintKey);
            hints.Add(multiple ? source.SourceName + ": " + note : note);
        }
        SourceWordingClassification[] beta = classifications
            .Where(source => source.Maturity == SourceWordingMaturity.Beta).ToArray();
        if (beta.Length > 0)
            hints.Add(ResolveText("plugins.betaHint", string.Join(", ", beta.Select(source => source.SourceName))));
        SourceWordingClassification[] experimental = classifications
            .Where(source => source.Maturity == SourceWordingMaturity.Experimental).ToArray();
        if (experimental.Length > 0)
            hints.Add(Texts.T("plugins.experimentalHint", string.Join(", ", experimental.Select(source => source.SourceName))));
        return hints;
    }

    /// <summary>Window title for the source activation confirmation dialog; Beta receives an explicit neutral title.</summary>
    internal static string ActivationTitle(SourceWordingMaturity maturity, string sourceName) =>
        maturity == SourceWordingMaturity.Beta
            ? ResolveText("activation.betaTitle", sourceName)
            : Texts.T("activation.title", sourceName);

    /// <summary>Integrity explanation for the source activation dialog; Beta sources use their own integrity wording.</summary>
    internal static string ActivationExplanation(SourceWordingMaturity maturity, bool requestsMismatchPermission, string sourceName) =>
        maturity == SourceWordingMaturity.Beta
            ? ResolveText(requestsMismatchPermission ? "activation.betaExplanation" : "activation.betaStrictExplanation", sourceName)
            : Texts.T(requestsMismatchPermission ? "activation.explanation" : "activation.strictExplanation", sourceName);

    internal static string DescribeCompact(IReadOnlyList<SourceWordingClassification> classifications)
    {
        if (classifications.Count == 0) return string.Empty;
        if (classifications.Count == 1) return DescribeLabels(classifications[0]);
        bool includeIds = HasDuplicateSourceNames(classifications);
        return string.Join(" · ", classifications.Select(classification =>
            DescribeAssociated(classification, detailed: false, includeId: includeIds)));
    }

    internal static string DescribeDetailed(IReadOnlyList<SourceWordingClassification> classifications)
    {
        if (classifications.Count == 0) return string.Empty;
        bool includeIds = HasDuplicateSourceNames(classifications);
        return string.Join("\n", classifications.Select(classification =>
            DescribeAssociated(classification, detailed: true, includeId: includeIds)));
    }

    /// <summary>Replaces only the exact legacy source-plugin sentence prefix; the remaining plugin text stays byte-accurate.</summary>
    internal static string DisplayDescription(PluginDescription plugin)
    {
        string legacyPrefix = LegacyOperatorLabel + plugin.Name + " source:";
        return plugin.Sources.Count > 0 && plugin.Description.StartsWith(legacyPrefix, StringComparison.Ordinal)
            ? Texts.T("sources.legacyDescriptionPrefix", plugin.Name) + plugin.Description[legacyPrefix.Length..]
            : plugin.Description;
    }

    private static bool HasDuplicateSourceNames(IReadOnlyList<SourceWordingClassification> classifications) =>
        classifications.GroupBy(classification => classification.SourceName, StringComparer.Ordinal)
            .Any(group => group.Count() > 1);

    private static string DescribeAssociated(SourceWordingClassification classification, bool detailed, bool includeId)
    {
        string maintenance = Texts.T(classification.Maintenance == SourceWordingMaintenance.Unknown && detailed
            ? "sources.maintenance.unverifiedDetail" : MaintenanceKey(classification.Maintenance));
        string maturity = MaturityText(classification.Maturity);
        string compact = DescribeLabels(classification);
        return (detailed, includeId) switch
        {
            (true, true) => Texts.T("sources.classificationDetailedWithId",
                classification.SourceName, classification.SourceId, maintenance, maturity),
            (true, false) => Texts.T("sources.classificationDetailed",
                classification.SourceName, maintenance, maturity),
            (false, true) => Texts.T("sources.classificationCompactTierWithId",
                classification.SourceName, classification.SourceId, compact),
            _ => Texts.T("sources.classificationCompactTierNamed",
                classification.SourceName, compact)
        };
    }

    internal static string DescriptionFingerprint(PluginDescription plugin) =>
        Convert.ToHexStringLower(SHA256.HashData(SdkJson.Serialize(plugin)));

    private static SourceWordingMaturity DeclaredMaturity(SourceMaturity maturity) => maturity switch
    {
        SourceMaturity.Experimental => SourceWordingMaturity.Experimental,
        _ => SourceWordingMaturity.Unclassified
    };

    private static bool ExactBinding(SourceWordingMaintenanceEvidence evidence, string? pluginOwnerId,
        string sourceId, string? executionRevision, string descriptionSha256) =>
        CompleteEvidence(evidence.PluginOwnerId, evidence.SourceId, evidence.ExecutionRevision, evidence.DescriptionSha256) &&
        DefinedMaintenance(evidence.Maintenance) &&
        evidence.PluginOwnerId == pluginOwnerId && evidence.SourceId == sourceId &&
        evidence.ExecutionRevision == executionRevision && evidence.DescriptionSha256 == descriptionSha256;

    private static bool ExactBinding(SourceWordingMaturityEvidence evidence, string? pluginOwnerId,
        string sourceId, string? executionRevision, string descriptionSha256) =>
        CompleteEvidence(evidence.PluginOwnerId, evidence.SourceId, evidence.ExecutionRevision, evidence.DescriptionSha256) &&
        DefinedMaturity(evidence.Maturity) &&
        evidence.PluginOwnerId == pluginOwnerId && evidence.SourceId == sourceId &&
        evidence.ExecutionRevision == executionRevision && evidence.DescriptionSha256 == descriptionSha256;

    private static bool CompleteEvidence(string? pluginOwnerId, string? sourceId,
        string? executionRevision, string? descriptionSha256) =>
        !string.IsNullOrWhiteSpace(pluginOwnerId) && !string.IsNullOrWhiteSpace(sourceId) &&
        !string.IsNullOrWhiteSpace(executionRevision) && !string.IsNullOrWhiteSpace(descriptionSha256);

    private static bool DefinedMaintenance(SourceWordingMaintenance maintenance) =>
        maintenance is SourceWordingMaintenance.MeowChan or SourceWordingMaintenance.ThirdParty;

    private static bool DefinedMaturity(SourceWordingMaturity maturity) =>
        maturity is SourceWordingMaturity.Stable or SourceWordingMaturity.Beta or SourceWordingMaturity.Experimental;

    private static string MaintenanceKey(SourceWordingMaintenance maintenance) => maintenance switch
    {
        SourceWordingMaintenance.MeowChan => "sources.maintenance.meowchan",
        SourceWordingMaintenance.ThirdParty => "sources.maintenance.thirdParty",
        _ => "sources.maintenance.unverified"
    };

    internal static string MaturityKey(SourceWordingMaturity maturity) => maturity switch
    {
        SourceWordingMaturity.Stable => "sources.maturity.stable",
        SourceWordingMaturity.Beta => "sources.maturity.beta",
        SourceWordingMaturity.Experimental => "sources.maturity.experimental",
        _ => "sources.maturity.unclassified"
    };

    internal static string MaturityText(SourceWordingMaturity maturity) => ResolveText(MaturityKey(maturity));

    /// <summary>
    /// Resolves a localization key through the shared catalog whenever present (including packs added by
    /// the localization package), falling back to an internal 12-language table so maturity labels, hints
    /// and Beta activation texts never expose raw keys before or across catalog updates.
    /// </summary>
    internal static string ResolveText(string key, params object?[] arguments)
    {
        if (BuiltInCatalog.English.ContainsKey(key))
            return Texts.T(key, arguments);
        if (!FallbackTexts.TryGetValue(key, out IReadOnlyDictionary<string, string>? translations))
            return Texts.T(key, arguments);
        string template = translations.TryGetValue(Texts.Language, out string? localized)
            ? localized
            : translations["en"];
        if (arguments.Length == 0) return template;
        try { return string.Format(Texts.Culture, template, arguments); }
        catch (FormatException) { return string.Format(CultureInfo.InvariantCulture, translations["en"], arguments); }
    }

    private static IReadOnlyDictionary<string, string> Twelve(
        string en, string de, string cs, string es, string fr, string it,
        string ja, string ko, string pl, string ptBr, string ru, string zhHans) =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = en, ["de"] = de, ["cs"] = cs, ["es"] = es, ["fr"] = fr, ["it"] = it,
            ["ja"] = ja, ["ko"] = ko, ["pl"] = pl, ["pt-BR"] = ptBr, ["ru"] = ru, ["zh-Hans"] = zhHans
        };

    internal static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> FallbackTexts =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["sources.maturity.beta"] = Twelve(
                en: "Beta",
                de: "Beta",
                cs: "Beta",
                es: "Beta",
                fr: "Bêta",
                it: "Beta",
                ja: "ベータ",
                ko: "베타",
                pl: "Beta",
                ptBr: "Beta",
                ru: "Бета",
                zhHans: "测试版"),
            ["sources.betaNote"] = Twelve(
                en: "Beta means core workflows work within the stated limits, while full long-term verification is still pending. It is not website-operator approval, and it does not relax integrity or activation checks.",
                de: "Beta heißt: Die Kernfunktionen laufen innerhalb der genannten Grenzen, eine vollständige Langzeitabnahme steht noch aus. Das ist keine Zustimmung des Websitebetreibers und lockert keine Integritäts- oder Aktivierungsprüfung.",
                cs: "Beta znamená, že hlavní funkce fungují v uvedených mezích, ale úplné dlouhodobé ověření ještě probíhá. Nejde o souhlas provozovatele webu a neuvolňuje to kontroly integrity ani aktivace.",
                es: "Beta significa que las funciones principales trabajan dentro de los límites indicados, mientras sigue pendiente la verificación completa a largo plazo. No es una aprobación del operador del sitio web y no relaja las comprobaciones de integridad ni de activación.",
                fr: "Bêta signifie que les fonctions principales fonctionnent dans les limites indiquées, tandis que la vérification complète à long terme reste en attente. Ce n’est pas une approbation de l’exploitant du site et cela n’assouplit aucun contrôle d’intégrité ou d’activation.",
                it: "Beta significa che le funzioni principali operano entro i limiti indicati, mentre la verifica completa a lungo termine è ancora in corso. Non rappresenta l’approvazione del gestore del sito e non allenta i controlli di integrità o attivazione.",
                ja: "ベータは、記載された制限内で主要機能が動作する一方、完全な長期検証がまだ完了していないことを示します。サイト運営者の承認ではなく、整合性チェックや有効化チェックを緩和するものでもありません。",
                ko: "베타는 명시된 제한 내에서 핵심 기능이 동작하지만 전체 장기 검증이 아직 완료되지 않았음을 뜻합니다. 웹사이트 운영자의 승인이 아니며 무결성 또는 활성화 검사를 완화하지 않습니다.",
                pl: "Beta oznacza, że główne funkcje działają w podanych granicach, ale pełna długoterminowa weryfikacja nadal trwa. Nie oznacza to zgody operatora serwisu i nie łagodzi kontroli integralności ani aktywacji.",
                ptBr: "Beta significa que os recursos principais funcionam dentro dos limites indicados, enquanto a verificação completa de longo prazo ainda está pendente. Não representa aprovação do operador do site nem flexibiliza verificações de integridade ou ativação.",
                ru: "Бета означает, что основные функции работают в указанных пределах, но полная долгосрочная проверка ещё не завершена. Это не одобрение оператора сайта и не ослабляет проверки целостности или активации.",
                zhHans: "测试版表示核心功能可在所述限制内正常工作，但完整的长期验证尚未完成。这并不代表网站运营方的认可，也不会放宽完整性或启用检查。"),
            ["plugins.betaHint"] = Twelve(
                en: "Beta sources: {0}. Check each source’s stated limits in Sources; integrity and activation checks remain unchanged.",
                de: "Beta-Quellen: {0}. Die jeweiligen Grenzen stehen unter Quellen; Integritäts- und Aktivierungsprüfungen bleiben unverändert.",
                cs: "Beta zdroje: {0}. Uvedená omezení každého zdroje najdete ve Zdrojích; kontroly integrity a aktivace zůstávají beze změny.",
                es: "Fuentes beta: {0}. Consulta los límites indicados de cada fuente en Fuentes; las comprobaciones de integridad y activación no cambian.",
                fr: "Sources bêta : {0}. Consultez les limites indiquées de chaque source dans Sources ; les contrôles d’intégrité et d’activation restent inchangés.",
                it: "Fonti beta: {0}. Controlla i limiti indicati di ciascuna fonte in Fonti; i controlli di integrità e attivazione restano invariati.",
                ja: "ベータソース: {0}。各ソースの制限は「ソース」で確認してください。整合性チェックと有効化チェックは変わりません。",
                ko: "베타 소스: {0}. 각 소스의 명시된 제한은 소스에서 확인하세요. 무결성 및 활성화 검사는 그대로 유지됩니다.",
                pl: "Źródła beta: {0}. Szczegółowe ograniczenia każdego źródła znajdziesz w sekcji Źródła; kontrole integralności i aktywacji pozostają bez zmian.",
                ptBr: "Fontes beta: {0}. Confira os limites indicados de cada fonte em Fontes; as verificações de integridade e ativação permanecem inalteradas.",
                ru: "Бета-источники: {0}. Указанные ограничения каждого источника доступны в разделе «Источники»; проверки целостности и активации остаются без изменений.",
                zhHans: "测试版来源：{0}。请在“来源”中查看各来源的说明限制；完整性和启用检查保持不变。"),
            ["activation.betaTitle"] = Twelve(
                en: "Activate {0} (Beta)",
                de: "{0} aktivieren (Beta)",
                cs: "Aktivovat {0} (Beta)",
                es: "Activar {0} (Beta)",
                fr: "Activer {0} (Bêta)",
                it: "Attiva {0} (Beta)",
                ja: "{0} を有効化（ベータ）",
                ko: "{0} 활성화 (베타)",
                pl: "Aktywuj {0} (Beta)",
                ptBr: "Ativar {0} (Beta)",
                ru: "Активировать {0} (Бета)",
                zhHans: "启用 {0}（测试版）"),
            ["activation.betaStrictExplanation"] = Twelve(
                en: "Confirming activates beta source {0} in this profile. Provider hashes, exact sizes, complete transfers and local integrity remain strict. Rounded provider sizes are retained as hints only. Existing watches may resume immediately after activation. These URLs continue after successful activation.",
                de: "Mit deiner Bestätigung aktivierst du die Beta-Quelle {0} in diesem Profil. Anbieterhashes, exakte Größen, vollständige Übertragung und lokale Integritätsprüfungen bleiben streng. Gerundete Größenangaben bleiben reine Hinweise. Bestehende Beobachtungen können sofort nach der Aktivierung weiterlaufen. Die eingegebenen URLs werden nach erfolgreicher Aktivierung aufgenommen.",
                cs: "Potvrzením aktivujete beta zdroj {0} v tomto profilu. Hashe poskytovatele, přesné velikosti, úplné přenosy a místní integrita zůstávají přísné. Zaokrouhlené velikosti od poskytovatele se uchovávají jen jako vodítko. Stávající sledování mohou po aktivaci ihned pokračovat. Tyto adresy URL budou po úspěšné aktivaci přijaty.",
                es: "Al confirmar, activas la fuente beta {0} en este perfil. Los hashes del proveedor, los tamaños exactos, las transferencias completas y la integridad local siguen siendo estrictos. Los tamaños redondeados del proveedor se conservan solo como referencia. Los seguimientos existentes pueden reanudarse de inmediato tras la activación. Estas URL continuarán tras completarse la activación.",
                fr: "La confirmation active la source bêta {0} dans ce profil. Les empreintes du fournisseur, les tailles exactes, les transferts complets et l’intégrité locale restent stricts. Les tailles arrondies du fournisseur ne sont conservées qu’à titre indicatif. Les suivis existants peuvent reprendre immédiatement après l’activation. Ces URL continueront après réussite de l’activation.",
                it: "La conferma attiva la fonte beta {0} in questo profilo. Gli hash del provider, le dimensioni esatte, i trasferimenti completi e l’integrità locale restano rigorosi. Le dimensioni arrotondate del provider vengono mantenute solo come indicazione. I monitoraggi esistenti possono riprendere subito dopo l’attivazione. Questi URL proseguiranno dopo l’attivazione.",
                ja: "確定すると、このプロファイルでベータソース {0} が有効になります。提供元ハッシュ、正確なサイズ、完全な転送、ローカル整合性の検証は引き続き厳格に行われます。丸められた提供元サイズは参考情報としてのみ保持されます。既存の監視は有効化直後に再開される場合があります。有効化が完了すると、これらの URL の処理が続行されます。",
                ko: "확인하면 이 프로필에서 베타 소스 {0}이(가) 활성화됩니다. 제공자 해시, 정확한 크기, 완전한 전송 및 로컬 무결성 검사는 계속 엄격하게 유지됩니다. 반올림된 제공자 크기는 참고용으로만 보관됩니다. 기존 감시는 활성화 직후 재개될 수 있습니다. 활성화에 성공하면 이 URL들이 계속 처리됩니다.",
                pl: "Potwierdzenie aktywuje źródło beta {0} w tym profilu. Sumy kontrolne dostawcy, dokładne rozmiary, pełne transfery i lokalna integralność pozostają rygorystyczne. Zaokrąglone rozmiary podane przez dostawcę są zachowywane wyłącznie jako wskazówka. Istniejące obserwacje mogą wznowić działanie natychmiast po aktywacji. Te adresy URL zostaną przetworzone po pomyślnej aktywacji.",
                ptBr: "Confirmar ativa a fonte beta {0} neste perfil. Hashes do provedor, tamanhos exatos, transferências completas e integridade local continuam rigorosos. Tamanhos arredondados do provedor são mantidos apenas como referência. Monitoramentos existentes podem ser retomados imediatamente após a ativação. Estas URLs continuarão após a ativação bem-sucedida.",
                ru: "Подтверждение активирует бета-источник {0} в этом профиле. Хеши провайдера, точные размеры, полнота передачи и локальная проверка целостности остаются строгими. Округлённые размеры от провайдера сохраняются только как подсказка. Существующие отслеживания могут возобновиться сразу после активации. Эти URL будут добавлены после успешной активации.",
                zhHans: "确认后将在此配置文件中启用测试版来源 {0}。提供方哈希、精确大小、完整传输和本地完整性检查仍保持严格。四舍五入的提供方大小仅作为提示保留。启用后，现有监视可能会立即恢复。启用成功后，这些 URL 将继续处理。"),
            ["activation.betaExplanation"] = Twelve(
                en: "Confirming activates beta source {0} and allows provider size or MD5 metadata differences in this profile. SHA256, local file integrity checks, complete transfers and actual byte limits remain strict. Existing watches may resume immediately after activation. The submitted URLs continue only after both activation and permission succeed.",
                de: "Mit deiner Bestätigung aktivierst du die Beta-Quelle {0} und erlaubst abweichende Anbieterangaben zu Dateigröße oder MD5 in diesem Profil. SHA256, lokale Integritätsprüfungen, vollständige Übertragung und tatsächliche Bytegrenzen bleiben streng. Bestehende Beobachtungen können sofort nach der Aktivierung weiterlaufen. Die eingegebenen URLs werden erst nach erfolgreicher Aktivierung und Freigabe aufgenommen.",
                cs: "Potvrzením aktivujete beta zdroj {0} a v tomto profilu povolíte odchylky ve velikosti nebo MD5 hlášené poskytovatelem. SHA256, místní kontroly integrity souborů, úplné přenosy a skutečné bajtové limity zůstávají přísné. Stávající sledování mohou po aktivaci ihned pokračovat. Zadané adresy URL budou přijaty až po úspěšné aktivaci i udělení oprávnění.",
                es: "Al confirmar, activas la fuente beta {0} y permites en este perfil diferencias de tamaño o MD5 declaradas por el proveedor. SHA256, las comprobaciones locales de integridad, las transferencias completas y los límites reales de bytes siguen siendo estrictos. Los seguimientos existentes pueden reanudarse de inmediato tras la activación. Las URL enviadas solo continuarán cuando tanto la activación como el permiso tengan éxito.",
                fr: "La confirmation active la source bêta {0} et autorise dans ce profil les écarts de taille ou de MD5 déclarés par le fournisseur. SHA256, les contrôles locaux d’intégrité, les transferts complets et les limites réelles d’octets restent stricts. Les suivis existants peuvent reprendre immédiatement après l’activation. Les URL soumises ne continuent qu’une fois l’activation et l’autorisation réussies.",
                it: "La conferma attiva la fonte beta {0} e consente in questo profilo differenze di dimensione o MD5 dichiarate dal provider. SHA256, i controlli locali di integrità dei file, i trasferimenti completi e i limiti reali in byte restano rigorosi. I monitoraggi esistenti possono riprendere subito dopo l’attivazione. Gli URL inviati proseguiranno solo dopo il buon esito sia dell’attivazione sia dell’autorizzazione.",
                ja: "確定すると、このプロファイルでベータソース {0} が有効になり、提供元のファイルサイズまたは MD5 メタデータの不一致が許可されます。SHA256、ローカルファイル整合性チェック、完全な転送、実際のバイト制限は引き続き厳格に行われます。既存の監視は有効化直後に再開される場合があります。送信された URL は、有効化と許可の両方が成功した後にのみ処理されます。",
                ko: "확인하면 이 프로필에서 베타 소스 {0}이(가) 활성화되며 제공자의 파일 크기 또는 MD5 메타데이터 불일치가 허용됩니다. SHA256, 로컬 파일 무결성 검사, 완전한 전송 및 실제 바이트 제한은 계속 엄격하게 유지됩니다. 기존 감시는 활성화 직후 재개될 수 있습니다. 제출한 URL은 활성화와 권한 저장이 모두 성공한 뒤에만 계속 처리됩니다.",
                pl: "Potwierdzenie aktywuje źródło beta {0} i zezwala w tym profilu na rozbieżności rozmiaru lub MD5 podawane przez dostawcę. SHA256, lokalne kontrole integralności plików, pełne transfery oraz rzeczywiste limity bajtów pozostają rygorystyczne. Istniejące obserwacje mogą wznowić działanie natychmiast po aktywacji. Przesłane adresy URL zostaną przetworzone dopiero po pomyślnej aktywacji i zapisaniu zgody.",
                ptBr: "Confirmar ativa a fonte beta {0} e permite neste perfil diferenças de tamanho ou MD5 informadas pelo provedor. SHA256, verificações locais de integridade de arquivos, transferências completas e limites reais de bytes continuam rigorosos. Monitoramentos existentes podem ser retomados imediatamente após a ativação. As URLs enviadas só continuam depois que a ativação e a permissão forem concluídas.",
                ru: "Подтверждение активирует бета-источник {0} и разрешает в этом профиле расхождения размера файла или MD5, сообщаемых провайдером. SHA256, локальные проверки целостности файлов, полнота передачи и фактические лимиты байтов остаются строгими. Существующие отслеживания могут возобновиться сразу после активации. Отправленные URL продолжат обработку только после успешной активации и сохранения разрешения.",
                zhHans: "确认后将在此配置文件中启用测试版来源 {0}，并允许提供方声明的文件大小或 MD5 元数据存在差异。SHA256、本地文件完整性检查、完整传输和实际字节限制仍保持严格。启用后，现有监视可能会立即恢复。仅在启用和授权均成功后，提交的 URL 才会继续处理。"),
            ["sources.maturityHint.konachan"] = Twelve(
                en: "Public search. Originals must come from konachan.com.",
                de: "Öffentliche Suche. Originale müssen von konachan.com stammen.",
                cs: "Veřejné vyhledávání. Originály musí pocházet z konachan.com.",
                es: "Búsqueda pública. Los originales deben proceder de konachan.com.",
                fr: "Recherche publique. Les originaux doivent provenir de konachan.com.",
                it: "Ricerca pubblica. Gli originali devono provenire da konachan.com.",
                ja: "公開検索。オリジナルファイルは konachan.com から取得される必要があります。",
                ko: "공개 검색. 원본 파일은 konachan.com에서 제공되어야 합니다.",
                pl: "Wyszukiwanie publiczne. Oryginały muszą pochodzić z konachan.com.",
                ptBr: "Busca pública. Os originais devem vir de konachan.com.",
                ru: "Публичный поиск. Оригиналы должны загружаться с konachan.com.",
                zhHans: "公开搜索。原图必须来自 konachan.com。"),
            ["sources.maturityHint.yandere"] = Twelve(
                en: "Public search. Previews and originals can come from different hosts.",
                de: "Öffentliche Suche. Vorschau und Original können von verschiedenen Hosts kommen.",
                cs: "Veřejné vyhledávání. Náhledy a originály mohou pocházet z různých hostitelů.",
                es: "Búsqueda pública. Las vistas previas y los originales pueden proceder de distintos servidores.",
                fr: "Recherche publique. Les aperçus et les originaux peuvent provenir d’hôtes différents.",
                it: "Ricerca pubblica. Anteprime e originali possono provenire da host diversi.",
                ja: "公開検索。プレビューとオリジナルは異なるホストから配信される場合があります。",
                ko: "공개 검색. 미리보기와 원본이 서로 다른 호스트에서 제공될 수 있습니다.",
                pl: "Wyszukiwanie publiczne. Podglądy i oryginały mogą pochodzić z różnych hostów.",
                ptBr: "Busca pública. Pré-visualizações e originais podem vir de hosts diferentes.",
                ru: "Публичный поиск. Предпросмотр и оригиналы могут загружаться с разных хостов.",
                zhHans: "公开搜索。预览图和原图可能来自不同主机。"),
            ["sources.maturityHint.safebooruorg"] = Twelve(
                en: "Search and previews. The provider does not supply a verifiable original size here.",
                de: "Suche und Vorschauen. Der Anbieter liefert hier keine prüfbare Originalgröße.",
                cs: "Vyhledávání a náhledy. Poskytovatel zde nedodává ověřitelnou velikost originálu.",
                es: "Búsqueda y vistas previas. El proveedor no suministra aquí un tamaño verificable del original.",
                fr: "Recherche et aperçus. Le fournisseur ne communique pas ici de taille vérifiable pour l’original.",
                it: "Ricerca e anteprime. Il provider non fornisce qui una dimensione verificabile dell’originale.",
                ja: "検索とプレビューに対応。提供元は検証可能なオリジナルサイズを返しません。",
                ko: "검색 및 미리보기 지원. 제공자가 검증 가능한 원본 크기를 제공하지 않습니다.",
                pl: "Wyszukiwanie i podglądy. Dostawca nie przekazuje tu weryfikowalnego rozmiaru oryginału.",
                ptBr: "Busca e pré-visualizações. O provedor não informa aqui um tamanho verificável para o original.",
                ru: "Поиск и предпросмотр. Провайдер не передаёт здесь проверяемый размер оригинала.",
                zhHans: "支持搜索和预览。提供方在此未提供可校验的原图大小。"),
            ["sources.maturityHint.gelbooru"] = Twelve(
                en: "API key and numeric user ID required for search. Automatic watchers are disabled. Original size is missing.",
                de: "API-Key und numerische Nutzer-ID für die Suche. Automatische Watcher sind gesperrt. Originalgröße fehlt.",
                cs: "Pro vyhledávání je vyžadován klíč API a číselné ID uživatele. Automatická sledování jsou zakázána. Chybí velikost originálu.",
                es: "Se requieren clave API e ID numérico de usuario para buscar. Los observadores automáticos están desactivados. Falta el tamaño del original.",
                fr: "Clé API et identifiant utilisateur numérique requis pour la recherche. Les observateurs automatiques sont désactivés. La taille de l’original est absente.",
                it: "Chiave API e ID utente numerico richiesti per la ricerca. I monitoraggi automatici sono disattivati. Manca la dimensione dell’originale.",
                ja: "検索には API キーと数値のユーザー ID が必要です。自動監視は無効です。オリジナルサイズが欠落しています。",
                ko: "검색에 API 키와 숫자 사용자 ID가 필요합니다. 자동 감시는 비활성화되어 있습니다. 원본 크기 정보가 없습니다.",
                pl: "Do wyszukiwania wymagane są klucz API i liczbowy identyfikator użytkownika. Automatyczne obserwacje są wyłączone. Brakuje rozmiaru oryginału.",
                ptBr: "Chave de API e ID numérico de usuário são obrigatórios para busca. Observadores automáticos estão desativados. Falta o tamanho do original.",
                ru: "Для поиска требуются API-ключ и числовой ID пользователя. Автоматические наблюдатели отключены. Размер оригинала отсутствует.",
                zhHans: "搜索需要 API 密钥和数字用户 ID。自动监视已禁用。缺少原图大小。"),
            ["sources.maturityHint.derpibooru"] = Twelve(
                en: "Search and previews work. Originals additionally require a provider MD5.",
                de: "Suche und Vorschau funktionieren. Originale erfordern zusätzlich eine MD5.",
                cs: "Vyhledávání a náhledy fungují. Originály navíc vyžadují MD5 od poskytovatele.",
                es: "La búsqueda y las vistas previas funcionan. Los originales requieren además un MD5 del proveedor.",
                fr: "La recherche et les aperçus fonctionnent. Les originaux nécessitent en plus une empreinte MD5 du fournisseur.",
                it: "Ricerca e anteprime funzionano. Gli originali richiedono inoltre un MD5 dal provider.",
                ja: "検索とプレビューが動作します。オリジナル取得には提供元の MD5 が追加で必要です。",
                ko: "검색과 미리보기가 동작합니다. 원본을 받으려면 제공자의 MD5가 추가로 필요합니다.",
                pl: "Wyszukiwanie i podglądy działają. Oryginały wymagają dodatkowo sumy MD5 od dostawcy.",
                ptBr: "Busca e pré-visualizações funcionam. Originais exigem adicionalmente um MD5 do provedor.",
                ru: "Поиск и предпросмотр работают. Для оригиналов дополнительно требуется MD5 от провайдера.",
                zhHans: "搜索和预览可用。原图还需要提供方额外的 MD5。"),
            ["sources.maturityHint.sushichan"] = Twelve(
                en: "Live threads and additional attachments are supported. No archive retrieval.",
                de: "Live-Threads und zusätzliche Anhänge unterstützt. Kein Archivabruf.",
                cs: "Podporována jsou aktivní vlákna a další přílohy. Bez načítání archivu.",
                es: "Se admiten hilos activos y archivos adjuntos adicionales. Sin recuperación de archivo.",
                fr: "Fils actifs et pièces jointes supplémentaires pris en charge. Aucune récupération d’archive.",
                it: "Supporta thread attivi e allegati aggiuntivi. Nessun recupero dall’archivio.",
                ja: "ライブスレッドと追加添付ファイルに対応しています。アーカイブ取得には対応していません。",
                ko: "라이브 스레드와 추가 첨부 파일을 지원합니다. 아카이브 조회는 지원하지 않습니다.",
                pl: "Obsługiwane są aktywne wątki i dodatkowe załączniki. Brak pobierania archiwum.",
                ptBr: "Threads ativos e anexos adicionais são suportados. Sem recuperação de arquivo.",
                ru: "Поддерживаются активные треды и дополнительные вложения. Загрузка из архива не поддерживается.",
                zhHans: "支持实时主题和附加附件。不支持归档获取。"),
            ["sources.maturityHint.uboachan"] = Twelve(
                en: "Originals are verified against the hash reported for each file.",
                de: "Originale werden mit dem je Datei gemeldeten Hash geprüft.",
                cs: "Originály se ověřují podle hashe hlášeného pro jednotlivé soubory.",
                es: "Los originales se verifican con el hash informado para cada archivo.",
                fr: "Les originaux sont vérifiés avec l’empreinte déclarée pour chaque fichier.",
                it: "Gli originali vengono verificati con l’hash dichiarato per ciascun file.",
                ja: "オリジナルファイルはファイルごとに報告されるハッシュで検証されます。",
                ko: "원본은 각 파일에 보고된 해시로 검증됩니다.",
                pl: "Oryginały są weryfikowane na podstawie sumy kontrolnej zgłoszonej dla każdego pliku.",
                ptBr: "Os originais são verificados com o hash informado para cada arquivo.",
                ru: "Оригиналы проверяются по хешу, переданному для каждого файла.",
                zhHans: "原图按每个文件声明的哈希进行校验。"),
            ["sources.maturityHint.dobrochan"] = Twelve(
                en: "Dobrochan Refuge under /vichan. Your previous switch remains valid.",
                de: "Dobrochan Refuge unter /vichan. Der bisherige Schalter bleibt gültig.",
                cs: "Dobrochan Refuge pod /vichan. Váš dosavadní přepínač zůstává v platnosti.",
                es: "Dobrochan Refuge en /vichan. Tu interruptor anterior sigue siendo válido.",
                fr: "Dobrochan Refuge sous /vichan. Votre réglage précédent reste valide.",
                it: "Dobrochan Refuge sotto /vichan. Il tuo interruttore precedente resta valido.",
                ja: "/vichan 配下の Dobrochan Refuge。従来の切り替え設定はそのまま有効です。",
                ko: "/vichan 경로의 Dobrochan Refuge입니다. 기존 스위치 설정이 그대로 유지됩니다.",
                pl: "Dobrochan Refuge pod /vichan. Dotychczasowy przełącznik pozostaje ważny.",
                ptBr: "Dobrochan Refuge em /vichan. Sua opção anterior continua válida.",
                ru: "Dobrochan Refuge по пути /vichan. Прежний переключатель остаётся действительным.",
                zhHans: "位于 /vichan 下的 Dobrochan Refuge。原有开关设置继续有效。"),
            ["sources.maturityHint.zzzchan"] = Twelve(
                en: "Live threads with SHA-256 verification. No archive fallback.",
                de: "Live-Threads mit SHA-256-Prüfung. Kein Archiv-Fallback.",
                cs: "Aktivní vlákna s ověřením SHA-256. Bez záložního archivu.",
                es: "Hilos activos con verificación SHA-256. Sin respaldo de archivo.",
                fr: "Fils actifs avec vérification SHA-256. Aucun repli vers une archive.",
                it: "Thread attivi con verifica SHA-256. Nessun fallback di archivio.",
                ja: "SHA-256 検証付きのライブスレッド。アーカイブへのフォールバックはありません。",
                ko: "SHA-256 검증을 사용하는 라이브 스레드. 아카이브 폴백은 없습니다.",
                pl: "Aktywne wątki z weryfikacją SHA-256. Brak awaryjnego archiwum.",
                ptBr: "Threads ativos com verificação SHA-256. Sem fallback de arquivo.",
                ru: "Активные треды с проверкой SHA-256. Без отката к архиву.",
                zhHans: "带 SHA-256 校验的实时主题。无归档回退。"),
            ["sources.maturityHint.bbwchan"] = Twelve(
                en: "Only the configured .link host is used. Catalog pages may be incomplete.",
                de: "Nur der konfigurierte .link-Host. Katalogseiten können unvollständig sein.",
                cs: "Používá se pouze nakonfigurovaný hostitel .link. Stránky katalogu mohou být neúplné.",
                es: "Solo se usa el host .link configurado. Las páginas del catálogo pueden estar incompletas.",
                fr: "Seul l’hôte .link configuré est utilisé. Les pages du catalogue peuvent être incomplètes.",
                it: "Viene usato solo l’host .link configurato. Le pagine del catalogo possono essere incomplete.",
                ja: "設定された .link ホストのみを使用します。カタログページは不完全な場合があります。",
                ko: "설정된 .link 호스트만 사용됩니다. 카탈로그 페이지가 불완전할 수 있습니다.",
                pl: "Używany jest wyłącznie skonfigurowany host .link. Strony katalogu mogą być niepełne.",
                ptBr: "Apenas o host .link configurado é usado. As páginas do catálogo podem estar incompletas.",
                ru: "Используется только настроенный хост .link. Страницы каталога могут быть неполными.",
                zhHans: "仅使用已配置的 .link 主机。目录页可能不完整。"),
            ["sources.maturityHint.capybarachan"] = Twelve(
                en: "Specify the board directly. No automatic webring.",
                de: "Board direkt angeben. Kein automatischer Webring.",
                cs: "Board zadejte přímo. Žádný automatický webring.",
                es: "Indica el tablón directamente. Sin webring automático.",
                fr: "Indiquez le salon directement. Aucun webring automatique.",
                it: "Indica direttamente la board. Nessun webring automatico.",
                ja: "ボードを直接指定してください。自動ウェブリングには対応していません。",
                ko: "보드를 직접 지정하세요. 자동 웹링은 지원하지 않습니다.",
                pl: "Podaj board bezpośrednio. Brak automatycznego webringu.",
                ptBr: "Informe o board diretamente. Sem webring automático.",
                ru: "Указывайте доску напрямую. Автоматический вебринг не поддерживается.",
                zhHans: "请直接指定板块。不支持自动网站联盟。")
        };
}
