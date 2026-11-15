using System.Globalization;

namespace Dictatia.Api.AIProcessing.Application;

/// <summary>Validates provider output and persisted extraction shapes before private proposal projection.</summary>
internal static class AiExtractionSchemaValidator
{
    private static readonly HashSet<string> HistoricalKinds = new(StringComparer.Ordinal)
    {
        "CUSTOMER_MENTION", "CONTACT_MENTION", "VISIT_PURPOSE", "CUSTOMER_NEED", "PRODUCT_MENTION",
        "COMPETITOR_MENTION", "ACTIVITY", "PENDING_ACTION", "COMMITMENT", "DATE", "FOLLOW_UP"
    };
    private static readonly HashSet<string> KindsV3 = new(HistoricalKinds, StringComparer.Ordinal) { "COMMERCIAL_SIGNAL" };
    private static readonly HashSet<string> ActivityTypes = new(StringComparer.Ordinal) { "VISIT", "CALL", "EMAIL", "MEETING", "MESSAGE" };
    private static readonly HashSet<string> ActivityStatuses = new(StringComparer.Ordinal) { "PLANNED", "COMPLETED", "CANCELLED" };
    private static readonly HashSet<string> ActorRoles = new(StringComparer.Ordinal) { "SELF", "TEAM", "CUSTOMER", "THIRD_PARTY", "UNKNOWN", "NOT_APPLICABLE" };
    private static readonly HashSet<string> ActionIntents = new(StringComparer.Ordinal) { "AGREED", "REQUESTED", "SUGGESTED", "OPPORTUNITY", "UNCONFIRMED", "NOT_APPLICABLE" };
    private static readonly HashSet<string> CommitmentCategories = new(StringComparer.Ordinal) { "TASK", "FOLLOW_UP", "DELIVERABLE", "OTHER" };
    private static readonly HashSet<string> CommercialSignals = new(StringComparer.Ordinal)
    {
        "NEED", "PRODUCT", "QUANTITY", "ISSUE", "COMPETITOR", "CONDITION", "OBJECTION", "DECISION",
        "OPPORTUNITY", "ESTIMATED_VALUE", "CUSTOMER_REQUEST", "OTHER"
    };
    private static readonly HashSet<string> TemporalKinds = new(StringComparer.Ordinal)
    {
        "ABSOLUTE_DATE", "RELATIVE_DAY", "RELATIVE_DURATION", "WEEKDAY", "APPROXIMATE_PERIOD", "TIME_OF_DAY", "DATE_RANGE"
    };
    private static readonly HashSet<string> TemporalTargets = new(StringComparer.Ordinal) { "ACTIVITY", "COMMITMENT", "FOLLOW_UP", "UNRESOLVED", "NOT_APPLICABLE" };
    private static readonly HashSet<string> TemporalConstraints = new(StringComparer.Ordinal)
    {
        "EXACT", "BEFORE", "ON_OR_BEFORE", "AFTER", "ON_OR_AFTER", "APPROXIMATE", "RANGE", "NOT_APPLICABLE"
    };
    private static readonly HashSet<string> RelativeUnits = new(StringComparer.Ordinal) { "MINUTE", "HOUR", "DAY", "WEEK", "MONTH" };
    private static readonly HashSet<string> Weekdays = new(StringComparer.Ordinal)
    {
        "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY", "SATURDAY", "SUNDAY"
    };
    private static readonly HashSet<string> WeekdayQualifiers = new(StringComparer.Ordinal) { "PREVIOUS", "THIS", "NEXT", "UNSPECIFIED" };
    private static readonly HashSet<string> TimeRoles = new(StringComparer.Ordinal) { "START", "END", "DEADLINE", "UNSPECIFIED", "NOT_APPLICABLE" };

    public static bool IsValidItems(
        int schemaVersion,
        IReadOnlyList<AiExtractedCommercialItem>? items,
        IReadOnlyList<AiJobClipTranscript> transcriptions) =>
        IsValidItems(schemaVersion, items, transcriptions, out _);

    public static bool IsValidItems(
        int schemaVersion,
        IReadOnlyList<AiExtractedCommercialItem>? items,
        IReadOnlyList<AiJobClipTranscript> transcriptions,
        out string? failureReason)
    {
        failureReason = null;
        if (schemaVersion is not (2 or 3))
        {
            failureReason = "unsupported_extraction_schema";
            return false;
        }
        if (items is null || items.Count > 50)
        {
            failureReason = "items_missing_or_over_limit";
            return false;
        }

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item is null)
            {
                failureReason = "item_null";
                return false;
            }
            if (!(schemaVersion == 2 ? HistoricalKinds : KindsV3).Contains(item.Kind))
            {
                failureReason = "item_kind_invalid";
                return false;
            }
            if (!(item.Certainty is "EXPLICIT" or "UNCERTAIN" || schemaVersion == 3 && item.Certainty == "INFERRED"))
            {
                failureReason = "item_certainty_invalid";
                return false;
            }
            if (item.ClipId == Guid.Empty)
            {
                failureReason = "item_clip_id_invalid";
                return false;
            }
            if (string.IsNullOrWhiteSpace(item.Text) || item.Text.Length > 2_000)
            {
                failureReason = "item_text_invalid";
                return false;
            }
            if (string.IsNullOrWhiteSpace(item.Evidence) || item.Evidence.Length > 1_000)
            {
                failureReason = "item_evidence_invalid";
                return false;
            }

            var source = transcriptions.SingleOrDefault(transcription => transcription.ClipId == item.ClipId);
            if (source is null)
            {
                failureReason = "item_clip_not_in_job_source";
                return false;
            }
            if (!source.Transcript.Contains(item.Evidence, StringComparison.Ordinal))
            {
                failureReason = "item_evidence_not_in_transcript";
                return false;
            }
            if (schemaVersion == 2)
            {
                if (item.Interpretation is not null)
                {
                    failureReason = "v2_item_has_v3_interpretation";
                    return false;
                }
                continue;
            }

            // V3 permits no semantic interpretation when the source is
            // ambiguous. Preserve the source item for owner review.
            if (item.Interpretation is null) continue;
            if (!IsValidInterpretation(item.Interpretation, item, index, items, out failureReason)) return false;
        }
        return true;
    }

    public static IReadOnlyList<AiExtractedCommercialItem>? NormalizeOptionalV3Semantics(
        int schemaVersion,
        IReadOnlyList<AiExtractedCommercialItem>? items) => NormalizeOptionalV3Semantics(schemaVersion, items, out _);

    public static IReadOnlyList<AiExtractedCommercialItem>? NormalizeOptionalV3Semantics(
        int schemaVersion,
        IReadOnlyList<AiExtractedCommercialItem>? items,
        out bool unresolvedLinks)
    {
        unresolvedLinks = false;
        if (schemaVersion != 3 || items is null) return items;
        // Leave malformed required fields to the strict structural validator.
        if (items.Count > 50 || items.Any(item => item is null || item.Text is null || item.Evidence is null ||
            item.Text.Length > 2_000 || item.Evidence.Length > 1_000)) return items;

        var normalized = items.ToArray();
        for (var index = 0; index < normalized.Length; index++)
        {
            var item = normalized[index];
            if (item?.Interpretation is not { } interpretation) continue;
            if (!IsValidInterpretation(interpretation, item, index, normalized, out var failureReason))
            {
                if (failureReason == "interpretation_value_invalid")
                {
                    normalized[index] = item with { Interpretation = null };
                    continue;
                }

                if (failureReason?.StartsWith("temporal_", StringComparison.Ordinal) == true && interpretation.Temporal is { } temporal)
                {
                    var safeTemporal = NormalizeTemporalForReview(temporal, item, index, normalized);
                    var safeInterpretation = interpretation with { Temporal = safeTemporal };
                    if (safeTemporal is not null &&
                        !IsValidInterpretation(safeInterpretation, item, index, normalized, out _))
                        safeInterpretation = safeInterpretation with { Temporal = null };
                    normalized[index] = item with { Interpretation = safeInterpretation };
                }
            }
        }

        for (var index = 0; index < normalized.Length; index++)
        {
            var item = normalized[index];
            if (item?.Interpretation?.Temporal is not { Target: "COMMITMENT" or "FOLLOW_UP", RelatedItemIndex: { } owner } temporal ||
                AiTemporalLinkValidator.SupportsOwner(normalized, index, owner)) continue;
            unresolvedLinks = true;
            normalized[index] = item with
            {
                Interpretation = item.Interpretation with { Temporal = temporal with { Target = "UNRESOLVED", RelatedItemIndex = null } }
            };
        }
        return normalized;
    }

    private static bool IsValidInterpretation(
        AiCommercialInterpretation interpretation,
        AiExtractedCommercialItem item,
        int itemIndex,
        IReadOnlyList<AiExtractedCommercialItem> items,
        out string? failureReason)
    {
        failureReason = null;
        if ((interpretation.ActivityType is not null && !ActivityTypes.Contains(interpretation.ActivityType)) ||
            (interpretation.ActivityStatus is not null && !ActivityStatuses.Contains(interpretation.ActivityStatus)) ||
            !ActorRoles.Contains(interpretation.ActorRole) || !ActionIntents.Contains(interpretation.ActionIntent) ||
            (interpretation.CommitmentCategory is not null && !CommitmentCategories.Contains(interpretation.CommitmentCategory)) ||
            (interpretation.CommercialSignal is not null && !CommercialSignals.Contains(interpretation.CommercialSignal)))
        {
            failureReason = "interpretation_value_invalid";
            return false;
        }

        var temporal = interpretation.Temporal;
        // Temporal interpretation may be nested on a date item or on the
        // activity/action item whose wording contains that reference. The
        // proposal projection resolves only compatible, evidence-backed
        // targets; other valid shapes remain private source data for review.
        if (temporal is null) return true;
        if (!TemporalKinds.Contains(temporal.Kind) || !TemporalTargets.Contains(temporal.Target) ||
            !TemporalConstraints.Contains(temporal.Constraint) || !TimeRoles.Contains(temporal.TimeRole) ||
            (temporal.RelativeUnit is not null && !RelativeUnits.Contains(temporal.RelativeUnit)) ||
            (temporal.Weekday is not null && !Weekdays.Contains(temporal.Weekday)) ||
            (temporal.WeekdayQualifier is not null && !WeekdayQualifiers.Contains(temporal.WeekdayQualifier)) ||
            (temporal.LocalDate is not null && !DateOnly.TryParseExact(temporal.LocalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) ||
            (temporal.EndLocalDate is not null && !DateOnly.TryParseExact(temporal.EndLocalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) ||
            (temporal.LocalTime is not null && !TimeOnly.TryParseExact(temporal.LocalTime, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) ||
            temporal.RelativeOffsetDays is < -3650 or > 3650 || temporal.RelativeAmount is < 1 or > 10000 ||
            temporal.CorroboratingDayOfMonth is < 1 or > 31 || temporal.RelatedItemIndex is < 0 or >= 50)
        {
            failureReason = "temporal_value_invalid";
            return false;
        }

        if (temporal.RelatedItemIndex is { } relatedIndex)
        {
            if (relatedIndex >= items.Count)
            {
                failureReason = "temporal_link_out_of_range";
                return false;
            }
            var targetItem = items[relatedIndex];
            if (targetItem.ClipId != item.ClipId)
            {
                failureReason = "temporal_link_crosses_source_clip";
                return false;
            }
            if (relatedIndex == itemIndex)
            {
                var selfLinkMatchesTarget =
                    (temporal.Target == "ACTIVITY" && item.Kind is ("ACTIVITY" or "VISIT_PURPOSE")) ||
                    (temporal.Target is ("COMMITMENT" or "FOLLOW_UP") && item.Kind is ("PENDING_ACTION" or "COMMITMENT"));
                if (!selfLinkMatchesTarget)
                {
                    failureReason = "temporal_self_link_target_kind_invalid";
                    return false;
                }
            }
            if (relatedIndex != itemIndex && temporal.Target == "ACTIVITY" && targetItem.Kind is not ("ACTIVITY" or "VISIT_PURPOSE"))
            {
                failureReason = "temporal_activity_link_kind_invalid";
                return false;
            }
            if (relatedIndex != itemIndex && temporal.Target is ("COMMITMENT" or "FOLLOW_UP") && targetItem.Kind is not ("PENDING_ACTION" or "COMMITMENT"))
            {
                failureReason = "temporal_commitment_link_kind_invalid";
                return false;
            }
            if (temporal.Target is "UNRESOLVED" or "NOT_APPLICABLE")
            {
                failureReason = "temporal_link_target_invalid";
                return false;
            }
        }

        if (temporal.Kind == "ABSOLUTE_DATE" && temporal.LocalDate is null) return true;
        // Missing optional temporal details remain unresolved for the user.
        return true;
    }

    private static AiTemporalInterpretation? NormalizeTemporalForReview(
        AiTemporalInterpretation temporal,
        AiExtractedCommercialItem item,
        int itemIndex,
        IReadOnlyList<AiExtractedCommercialItem> items)
    {
        if (!TemporalKinds.Contains(temporal.Kind)) return null;

        var directTarget = item.Kind switch
        {
            "ACTIVITY" or "VISIT_PURPOSE" => "ACTIVITY",
            "PENDING_ACTION" or "COMMITMENT" => "COMMITMENT",
            _ => "UNRESOLVED"
        };
        var target = TemporalTargets.Contains(temporal.Target) ? temporal.Target : directTarget;
        var constraint = TemporalConstraints.Contains(temporal.Constraint) ? temporal.Constraint : "NOT_APPLICABLE";
        var timeRole = TimeRoles.Contains(temporal.TimeRole) ? temporal.TimeRole : "UNSPECIFIED";
        var relativeUnit = temporal.RelativeUnit is not null && RelativeUnits.Contains(temporal.RelativeUnit)
            ? temporal.RelativeUnit
            : null;
        var weekday = temporal.Weekday is not null && Weekdays.Contains(temporal.Weekday) ? temporal.Weekday : null;
        var weekdayQualifier = temporal.WeekdayQualifier is not null && WeekdayQualifiers.Contains(temporal.WeekdayQualifier)
            ? temporal.WeekdayQualifier
            : null;
        var localDate = IsValidLocalDate(temporal.LocalDate) ? temporal.LocalDate : null;
        var endLocalDate = IsValidLocalDate(temporal.EndLocalDate) ? temporal.EndLocalDate : null;
        var localTime = IsValidLocalTime(temporal.LocalTime) ? temporal.LocalTime : null;
        var relativeOffsetDays = temporal.RelativeOffsetDays is >= -3650 and <= 3650 ? temporal.RelativeOffsetDays : null;
        var relativeAmount = temporal.RelativeAmount is >= 1 and <= 10000 ? temporal.RelativeAmount : null;
        var corroboratingDay = temporal.CorroboratingDayOfMonth is >= 1 and <= 31 ? temporal.CorroboratingDayOfMonth : null;
        var relatedItemIndex = temporal.RelatedItemIndex;

        if ((temporal.Weekday is not null && weekday is null) ||
            (temporal.WeekdayQualifier is not null && weekdayQualifier is null) ||
            (temporal.CorroboratingDayOfMonth is not null && corroboratingDay is null))
            target = "UNRESOLVED";

        if (temporal.Kind == "DATE_RANGE" && (localDate is null) != (endLocalDate is null))
        {
            localDate = null;
            endLocalDate = null;
        }

        if (relatedItemIndex is { } link && !IsValidTemporalLink(temporal.Target, item, itemIndex, items, link))
        {
            relatedItemIndex = null;
            if (directTarget == "UNRESOLVED" || !IsTargetCompatibleWithSource(target, item.Kind))
                target = "UNRESOLVED";
        }
        if (target is "UNRESOLVED" or "NOT_APPLICABLE") relatedItemIndex = null;

        return temporal with
        {
            Target = target,
            Constraint = constraint,
            TimeRole = timeRole,
            RelativeUnit = relativeUnit,
            Weekday = weekday,
            WeekdayQualifier = weekdayQualifier,
            LocalDate = localDate,
            EndLocalDate = endLocalDate,
            LocalTime = localTime,
            RelativeOffsetDays = relativeOffsetDays,
            RelativeAmount = relativeAmount,
            CorroboratingDayOfMonth = corroboratingDay,
            RelatedItemIndex = relatedItemIndex
        };
    }

    private static bool IsValidTemporalLink(
        string target,
        AiExtractedCommercialItem source,
        int sourceIndex,
        IReadOnlyList<AiExtractedCommercialItem> items,
        int targetIndex)
    {
        if (targetIndex < 0 || targetIndex >= items.Count || items[targetIndex] is not { } linked || linked.ClipId != source.ClipId)
            return false;
        if (targetIndex == sourceIndex) return IsTargetCompatibleWithSource(target, source.Kind);
        return target switch
        {
            "ACTIVITY" => linked.Kind is "ACTIVITY" or "VISIT_PURPOSE",
            "COMMITMENT" or "FOLLOW_UP" => linked.Kind is "PENDING_ACTION" or "COMMITMENT",
            _ => false
        };
    }

    private static bool IsTargetCompatibleWithSource(string target, string itemKind) =>
        (target == "ACTIVITY" && itemKind is ("ACTIVITY" or "VISIT_PURPOSE")) ||
        (target is ("COMMITMENT" or "FOLLOW_UP") && itemKind is ("PENDING_ACTION" or "COMMITMENT"));

    private static bool IsValidLocalDate(string? value) => value is null ||
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool IsValidLocalTime(string? value) => value is null ||
        TimeOnly.TryParseExact(value, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
