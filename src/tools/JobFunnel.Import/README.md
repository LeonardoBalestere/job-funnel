# Import of the prototype's postings

The owner's one-off import of the postings tracked before this system existed (#52). It is separate
from the MCP server because the search agent's tools cannot change Opportunities or read notes
(ADR 0004, Funnel rule 10). For each posting of the file it:

1. registers the posting in Catalog (`POST /v1/postings`) with its channel and origin, unless Funnel
   already has its Opportunity under the normalized id;
2. waits for Funnel to create the Opportunity from `PostingCataloged`;
3. moves the Opportunity to the file's Status with one Transition, with the Discard Reason when it
   is Discarded;
4. sets its notes, when it has none.

Running it again changes nothing: a posting whose Opportunity already has the Status and the notes
is left alone. What the owner changed after an earlier run is kept and reported, not overwritten: a
later Status, a discard, or other notes. A posting the file gets wrong (a link that is not http or
https, an unknown Status or Discard Reason, a discard reason without Discarded, the same normalized
link twice) is skipped and reported, and the rest is imported; the exit code is then 1.

The Transitions are dated when the import runs, not when they happened in the prototype, so the
Follow-up Period of an imported Applied or Interview Opportunity starts at the import.

## The file

A JSON array, in camelCase, with enums by name. Unknown fields are refused, so a typo does not go
unnoticed.

```json
[
  {
    "url": "https://www.linkedin.com/jobs/view/4012345678/",
    "title": "Senior Backend Engineer",
    "company": "Acme",
    "location": "São Paulo",
    "workMode": "Remote",
    "level": "Senior",
    "international": false,
    "salaryText": "R$ 20k",
    "channel": "LinkedIn",
    "origin": "AutomatedSearch",
    "fitScore": 80,
    "fitReason": "Matches .NET and AWS",
    "publishedAt": "2026-11-30",
    "terms": [".NET", "AWS"],
    "status": "Discarded",
    "discardReason": "RejectedByCompany",
    "notes": "Recruiter call on 12/02"
  }
]
```

| Field | Required | Values |
| --- | --- | --- |
| `url`, `title`, `company`, `channel` | yes | |
| `workMode` | yes | `Remote`, `Hybrid`, `OnSite` |
| `origin` | yes | `AutomatedSearch`, `EmailAlert`, `Manual` (a manual posting has no fit) |
| `status` | yes | `New`, `ToApply`, `Applied`, `Interview`, `Offer`, `Accepted`, `Discarded` |
| `discardReason` | with `Discarded` only | `NotInterested`, `RejectedByCompany`, `NoResponse`, `PostingClosed`, `OfferDeclined`, `Duplicate` |
| the rest | no | as in `POST /v1/postings` |

## Running it

The owner's access token is read from `JOB_FUNNEL_TOKEN`, never from the command line, so it stays
out of the shell history. Copy it from the signed-in web app: in its tab's developer tools, the
session storage entry `funnel.accessToken`, its `token` field. With the API's host name (the
`API_HOSTNAME` repository variable):

```sh
read -rs JOB_FUNNEL_TOKEN && export JOB_FUNNEL_TOKEN
dotnet run --project src/tools/JobFunnel.Import -- prototype.json https://$API_HOSTNAME --dry-run
dotnet run --project src/tools/JobFunnel.Import -- prototype.json https://$API_HOSTNAME
unset JOB_FUNNEL_TOKEN
```

The dry run reads the same and prints, per posting, what the run would do. An access token lasts an
hour; if it runs out midway, sign in again and run the import again, which picks up where it stopped.
