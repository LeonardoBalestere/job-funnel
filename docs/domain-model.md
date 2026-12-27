# Domain model

Fields, rules and scenarios for each context. The vocabulary is defined in each context's `CONTEXT.md`; see the [context map](../CONTEXT-MAP.md).

Every aggregate, document and event carries a `tenantId`. It is omitted from the tables below.

## Catalog

### Job Posting

Aggregate root.

| Field | Type | Rule |
|---|---|---|
| `id` | string | First 16 hexadecimal characters, in lowercase, of the SHA-1 of the normalized link encoded as UTF-8; see [Link normalization](#link-normalization) |
| `aliases` | list of string | Ids of merged duplicates and ids derived before normalization. `list_posting_ids` returns them all |
| `url` | string | The normalized link |
| `title` | string | Required |
| `company` | string | Required |
| `location` | string | Free text |
| `workMode` | enum | `Remote`, `Hybrid`, `OnSite` |
| `level` | string | Free text, as published |
| `international` | boolean | |
| `salaryText` | string | As published; may be empty |
| `yearsRequired` | integer | Optional |
| `channelId` | reference | Null while the channel is a pending mapping suggestion |
| `rawChannel` | string | As received |
| `origin` | enum | `AutomatedSearch`, `EmailAlert`, `Manual` |
| `fit` | object | `score` (0 to 100), `reason`, `assessedAt`. Null for a manual posting |
| `terms` | list | Each with `rawSpelling`, `termId` (null while pending) and `requirementLevel` |
| `publishedAt` | date | Optional |
| `foundAt` | date-time | Required |
| `version` | integer | Incremented on every change; carried by events |

`requirementLevel` is one of `Required`, `NiceToHave`, `Mentioned`.

Rules:

1. Submitting an id or alias that already exists changes nothing.
2. A posting's content changes only through curation or a duplicate merge. The search agent never edits an existing posting.
3. A new posting whose normalized company and title match an existing one, under a different link, creates a duplicate candidate.
4. In a merge one posting survives and the other becomes its alias.

### Link normalization

A posting's link is normalized before its id is derived, so that links to the same posting give the same id:

1. `http` becomes `https`.
2. The scheme and host become lowercase, and a host name is written in its ASCII form (Punycode). The path keeps its case.
3. The default port is removed: 443, or 80 on an `http` link. Any other port is kept.
4. The fragment is removed.
5. A query parameter is removed only if its name is on a fixed list of tracking parameters, compared exactly, case included: any name starting with `utm_`, and `gclid`, `fbclid`, `mc_cid`, `mc_eid`, `trk`, `refId`, `trackingId`. Empty parameters are removed too. The remaining parameters keep their values as written and are sorted by name, in character-code order; parameters with the same name keep their order.
6. The link is written as .NET's `Uri.AbsoluteUri` writes it once parsed: dot segments resolved, backslashes as slashes, spaces and characters outside ASCII percent-encoded. The normalized link is ASCII.

The list removes only known tracking parameters on purpose, because the two possible errors do not cost the same. One posting left under two ids becomes a duplicate candidate that the owner resolves (rule 3). Two postings merged under one id lose one of them silently.

| Link | Normalized link | Id |
|---|---|---|
| `https://jobs.example/fictitious/backend-engineer` | `https://jobs.example/fictitious/backend-engineer` | `5c3393ea0baea3b0` |
| `http://Jobs.Example:80/fictitious/backend-engineer#apply` | `https://jobs.example/fictitious/backend-engineer` | `5c3393ea0baea3b0` |
| `https://jobs.example/fictitious/backend-engineer?utm_source=newsletter&utm_medium=email&gclid=EAIaIQ` | `https://jobs.example/fictitious/backend-engineer` | `5c3393ea0baea3b0` |
| `https://jobs.example/Fictitious/Backend-Engineer` | `https://jobs.example/Fictitious/Backend-Engineer` | `1f5526a22d5cd350` |
| `https://jobs.example/jobs/view?trk=public_jobs&currentJobId=4012&refId=a1b2&trackingId=c3d4` | `https://jobs.example/jobs/view?currentJobId=4012` | `d8d25da61f3caa4e` |
| `https://jobs.example/apply?team=platform&id=4012&fbclid=IwAR0&mc_cid=5f&mc_eid=9b` | `https://jobs.example/apply?id=4012&team=platform` | `183742d60dcf0eb2` |
| `https://jobs.example/apply?id=4013&team=platform` | `https://jobs.example/apply?id=4013&team=platform` | `9e403fadfc606cf0` |
| `https://jobs.example/apply?id=4012&team=platform&ref=newsletter` | `https://jobs.example/apply?id=4012&ref=newsletter&team=platform` | `2dd8f2abcd0e1a47` |
| `https://jobs.example:8443/fictitious/backend-engineer` | `https://jobs.example:8443/fictitious/backend-engineer` | `781db275bfe7592f` |
| `https://jobs.example` | `https://jobs.example/` | `50cb0eebe3911031` |
| `https://jobs.example/vagas/desenvolvedor sênior` | `https://jobs.example/vagas/desenvolvedor%20s%C3%AAnior` | `9fbdab883bccaa06` |
| `https://Empregos.Ação.example/vagas/backend` | `https://empregos.xn--ao-siap.example/vagas/backend` | `ce4f9cdd87d42950` |

Until Catalog exists, Funnel derives the ids of the postings the owner registers by hand with the same function, which phase 2 moves into Catalog unchanged.

### Term

| Field | Type | Rule |
|---|---|---|
| `id` | string | |
| `name` | string | Canonical form; unique per tenant |
| `category` | string | |
| `spellings` | list of string | A spelling belongs to exactly one term |
| `coverage` | enum | `Have`, `Partial`, `Unconfirmed`, `Gap` |
| `evidence` | string | What supports the coverage |
| `updatedAt` | date-time | |

### Channel

`id`, `name`, `aliases`.

### Mapping Suggestion

| Field | Type | Rule |
|---|---|---|
| `id` | string | |
| `kind` | enum | `Term`, `Channel` |
| `rawValue` | string | The unknown spelling or channel |
| `suggestedTargetId` | reference | Existing term or channel proposed by the search agent; or |
| `suggestedNewName` | string | name proposed for a new one |
| `occurrences` | integer | How many postings carry the raw value |
| `status` | enum | `Pending`, `Approved`, `Merged`, `Ignored` |
| `decidedAt` | date-time | |

An ignored raw value is remembered, so it does not return as a new suggestion.

### Duplicate Candidate

`existingPostingId`, `newPostingId`, `status` (`Pending`, `Merged`, `Distinct`), `detectedAt`, `decidedAt`.

Company and title match when they are equal ignoring case, accents, punctuation and spacing. A new posting pairs with the oldest posting of the tenant that matches it. On a merge the existing posting survives and the new one becomes its alias; its other pending pairs move to the survivor, and Catalog publishes `PostingRecataloged` with the survivor's aliases. A distinct pair closes for good: resubmitting either link changes nothing, so it does not come back.

### Curation flow

1. The search agent reads the taxonomy and submits terms and channels in canonical form when it recognizes them.
2. An unknown spelling or channel becomes a mapping suggestion, with the agent's proposed mapping.
3. The owner approves, merges or ignores it.
4. Each decision recatalogs the affected postings and publishes `TaxonomyChanged`.

A spelling matches a Term's spelling, and a channel a Channel's name or alias, when the two are equal ignoring case and repeated spaces. Punctuation and accents count, so `C#`, `C++` and `C` are three spellings. Within a tenant a spelling belongs to one Term.

Until the owner decides it, a pending spelling stays on the posting under its own name: `PostingCataloged` and `PostingRecataloged` carry it in `terms` as received, and a pending channel in `channel` as received, so the funnel can be searched by them. Only the Terms the Taxonomy knows are in the events' `classifiedTerms`, with their ids and requirement levels, and only a known Channel has a `channelId`. A decision recatalogs the postings it affects in the same transaction as the decision itself, so a restart never leaves part of them behind. A pending raw value is listed from the postings that carry it; its Mapping Suggestion is stored once the search agent proposes a mapping or the owner decides it, and the search agent's first proposal is the one kept.

## Funnel

### Opportunity

Aggregate root.

| Field | Type | Rule |
|---|---|---|
| `id` | GUID | |
| `postingId` | string | Unique per tenant |
| `status` | enum | `New`, `ToApply`, `Applied`, `Interview`, `Offer`, `Accepted`, `Discarded` |
| `discardReason` | enum | Set if and only if the status is `Discarded` |
| `notes` | string | Edited only by the owner |
| `appliedAt` | date-time | Set the first time the opportunity reaches `Applied` or a later status. A correction to a status before `Applied` clears it, and the next time the opportunity reaches `Applied` or later sets it again |
| `lastFollowUpAt` | date-time | Set when the owner records a follow-up |
| `createdAt`, `updatedAt` | date-time | |
| `version` | integer | Concurrency control; carried by events |
| Posting snapshot | columns | `title`, `company`, `url`, `location`, `workMode`, `level`, `international`, `salaryText`, `channel`, `origin`, `fitScore`, `fitReason`, `publishedAt`, `terms`, `postingVersion`. `terms` holds the canonical names only, so the funnel can be searched by them |

`discardReason` is one of `NotInterested`, `RejectedByCompany`, `NoResponse`, `PostingClosed`, `OfferDeclined`, `Duplicate`.

### Transition

Entity of the opportunity.

| Field | Type | Rule |
|---|---|---|
| `id` | GUID | |
| `fromStatus`, `toStatus` | enum | |
| `discardReason` | enum | Present when `toStatus` is `Discarded` |
| `occurredAt` | date-time | |
| `actor` | enum | `Owner`, `System` |
| `voided` | boolean | True when a later correction undid this transition |

### Reminder Settings

One per tenant.

| Field | Type | Default |
|---|---|---|
| `followUpDays` | integer | 7 |
| `noResponseDays` | integer | 30 |
| `emailEnabled` | boolean | |
| `emailSchedule` | day of week and time | |
| `timeZone` | string | |
| `recipientEmail` | string | |

### Rules

1. An opportunity is created only by consuming `PostingCataloged`. It starts as `New` when the posting's origin is automatic and as `ToApply` when it is manual.
2. Moving forward may skip statuses. Skipped statuses count as reached.
3. Moving to an earlier status is a correction: the transitions it undoes are voided and leave the metrics. They are the latest transitions that left the opportunity past that status, a discard counting as leaving it at the status it was discarded from; voided transitions stay in the history. A discarded opportunity is reopened, not corrected.
4. Reopening a discarded opportunity returns it to the status it had before the discard and clears the discard reason. The discard is not voided.
5. Discarding requires a reason.
6. An opportunity is due for a follow-up when its status is `Applied` or `Interview` and `followUpDays` have passed since the later of entering that status and the last follow-up. Editing notes does not restart the period. A correction back to a status counts from when the opportunity first reached it in the transitions that still count (from the correction itself if it had only skipped past it); reopening a discarded opportunity enters its status again. Only `Applied` and `Interview` take a follow-up.
7. The system discards an opportunity with reason `NoResponse` after `noResponseDays` in `Applied` without a transition. The owner can reopen it. The period counts from the latest transition; a follow-up is not one, so it does not postpone the discard. Processing the deadlines is idempotent and never runs for the demonstration tenant.
8. The posting snapshot is updated only when the received posting version is greater than the stored one.
9. When two postings are merged and both have an opportunity, the one further along survives and the other is discarded with reason `Duplicate`.
10. The search agent has no operation over opportunities.

### Reminders

On the scheduled day the Reminders function asks Funnel to process deadlines (rule 7) and then for the opportunities due for a follow-up (rule 6). With an empty list no email is sent.

## Dashboard

### Timeline

One document per opportunity.

| Field | Type |
|---|---|
| `opportunityId`, `postingId` | ids |
| `channel`, `origin`, `level`, `international` | from the posting |
| `fitScore` | integer |
| `foundAt`, `appliedAt` | date-time |
| `currentStatus`, `discardReason` | enum |
| `stagesReached` | list of status and date, excluding voided transitions |
| `terms` | list of `termId` and `requirementLevel` |
| `opportunityVersion`, `postingVersion` | integers; a write is applied only when the incoming version is greater |

### Term Coverage

One document per term: `termId`, `name`, `category`, `coverage`.

### Metrics

| Metric | Definition |
|---|---|
| Conversion between statuses | Of the opportunities that reached a status, the fraction that reached the next one |
| Average time per status | Mean number of days between entering and leaving each status |
| Response rate per channel | Responses divided by the opportunities applied to longer ago than the response window |
| Fit of those that advanced | Mean fit score of opportunities that reached `Interview`, against that of the discarded ones |
| New postings per day | Daily count, by origin |
| Term coverage | Coverage of the 20 terms that postings ask for most |

A response is an applied opportunity that reached `Interview` or `Offer`, or was discarded with reason `RejectedByCompany`. The response window is 14 days.

Metrics are computed by aggregation over timelines. The result is cached per tenant and filter, and the cache is invalidated when an event for that tenant arrives.

How each is read, where the definitions leave it open:

- Conversion counts, for each status of the funnel, the opportunities that reached it and the fraction of those that also reached the next; a posting added by hand starts at `ToApply` and never counts as reaching `New`.
- Time in a status runs from entering it to entering the next stage, or to the discard; an opportunity still in the status, or one that skipped it on the way forward, does not count.
- The fit of the discarded counts every discarded opportunity with a score, whatever the reason.
- New postings per day and the applications are counted over the period asked for, 7 to 90 days, today included; the response rate and the fit cover every timeline.
- Term coverage counts each posting once per term and lists only terms the taxonomy has announced and not merged away.

## Scenarios

| Scenario | Behaviour |
|---|---|
| A job board republishes, under another link, a posting the owner already applied to | It enters as a new posting and creates a duplicate candidate. On merge it becomes an alias, and its opportunity, if any, is discarded with reason `Duplicate` |
| The company reopens the same position months later | Same link: the submission is ignored and the owner reopens the opportunity by hand. New link: a new posting and a new opportunity |
| The owner changes a status by mistake | Moving back is a correction; the wrong transition does not count in conversion |
| The owner asks for a response and the company stays silent | Recording the follow-up restarts the period; the opportunity is due again after `followUpDays` |
| A term is merged into another during curation | The affected postings are recataloged and their timelines updated |
| The search agent resubmits a whole batch after a failure | Nothing is duplicated: the ids already exist |
| A position has several interview rounds | One `Interview` status; the rounds are kept in the notes |
| The owner adds a posting by hand that the search later finds | The manual posting already went through Catalog, so its id is known and the search agent skips it |
