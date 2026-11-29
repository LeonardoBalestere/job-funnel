# Phase 0, question 3: MassTransit and MediatR licences

Are MassTransit and MediatR still under commercial licences in their current versions? ([roadmap](../roadmap.md), [ADR 0005](../adr/0005-rabbitmq-with-the-plain-client.md))

Researched on 2026-11-25 against primary sources only: NuGet.org, the projects' GitHub repositories, and the maintainers' own sites and licence documents. Every source was accessed on 2026-11-25. Licence and site text is paraphrased, with clause numbers, rather than quoted. This is a reading of published terms, not legal advice.

## Answer

- **MassTransit: yes, commercial.** The current major version is v9 (latest stable 9.3.0, 2026-11-18). It is licensed only under Massient, Inc.'s proprietary MassTransit Commercial Software License Agreement. There is no free tier. Organisations with less than US$1M revenue may be eligible for a 100% discount, but no source says whether an individual's personal project does. v8 (Apache 2.0) is the last open-source line, and the vendor says its support ends on 31 December 2026.
- **MediatR: partly commercial.** The current major version is v15 (15.0.0, 2026-11-12). Since 13.0.0 it has been dual-licensed: either the Reciprocal Public License 1.5 (RPL 1.5, an OSI-approved copyleft licence) or Lucky Penny Software's commercial licence. The commercial licence includes a free Community License for individuals and organisations under US$5M revenue, and this project meets the published criteria. Without a key, MediatR only logs a warning.
- **ADR 0005 reason (a) does not hold as written.** It is accurate for MassTransit. For MediatR it is incomplete: the Apache 2.0 line did end at 12.5.0, but the current versions also have an open-source (copyleft) option and a free Community License that this project qualifies for. Licensing cost is therefore not a reason to reject MediatR here. The rejection of both libraries still stands on reason (b), that they hide the mechanics the project is meant to exercise.

Suggested replacement for the bullet on line 12 of ADR 0005:

> - **MassTransit, and MediatR for in-process dispatch.** Rejected: they hide the mechanics this project is meant to exercise. Licensing is a secondary point: MassTransit v9 is commercial only, and v8, the last Apache 2.0 line, is supported only until 31 December 2026; MediatR 13 and later are dual-licensed under RPL 1.5 or a commercial licence whose free Community tier this project would qualify for.

## MassTransit

### 1. Current major version and latest release

- The latest stable release is **9.3.0**, published on NuGet on 2026-11-18. The v9 line began with 9.0.0 on 2026-01-06. ([NuGet registration, 9.2.4 to 9.3.1-develop page](https://api.nuget.org/v3/registration5-gz-semver2/masstransit/page/9.2.4/9.3.1-develop.244.json), [NuGet registration, 8.5.5 to 9.1.0-develop page](https://api.nuget.org/v3/registration5-gz-semver2/masstransit/page/8.5.5/9.1.0-develop.100.json))
- Later NuGet versions exist only as prereleases (9.3.1-develop.242 to .244). ([NuGet version list](https://api.nuget.org/v3-flatcontainer/masstransit/index.json)) The vendor change log already has a 9.3.1 entry. ([change log](https://masstransit.massient.com/reference/change-log/))
- The NuGet page names `github.com/Massient/MassTransit` as the source repository, but that repository is not public (the GitHub API returns 404). ([NuGet MassTransit 9.3.0](https://www.nuget.org/packages/MassTransit/9.3.0), [GitHub API](https://api.github.com/repos/Massient/MassTransit))
- The public repository, `MassTransit/MassTransit`, holds the v8 code. Its default branch is `develop`, and its latest commits (2026-10-10) set the version to 8.5.12 and port RabbitMQ reconnect fixes back from v9. It has no published GitHub releases. ([commits on develop](https://github.com/MassTransit/MassTransit/commits/develop), [releases API](https://api.github.com/repos/MassTransit/MassTransit/releases))
- `masstransit.io` now redirects (HTTP 307) to `masstransit.massient.com`, the vendor-hosted documentation. ([masstransit.io](https://masstransit.io/))

### 2. Licence of the current version

- No 9.x stable release on NuGet has an SPDX licence expression. Every one points to `https://massient.com/license`. ([NuGet registration](https://api.nuget.org/v3/registration5-gz-semver2/masstransit/page/9.2.4/9.3.1-develop.244.json))
- The 9.3.0 package README says: "MassTransit is a commercial product that must be licensed." The README also says earlier versions stay under a permissive open-source licence. The listed copyright holder is Massient, Inc. ([NuGet MassTransit 9.3.0](https://www.nuget.org/packages/MassTransit/9.3.0))
- The licence is the **MassTransit Commercial Software License Agreement** between the licensee and Massient, Inc., a Delaware corporation. The page says it was last updated on 17 September 2026. It applies to v9 and later, and grants use during the subscription term, subject to payment of fees (§1). v8 and earlier remain free and open source under their original licences, but this agreement does not support them (§3). ([Massient licence](https://massient.com/license))
- It is sold as an annual subscription, either Single Line (one product) or Multiple Line, at a flat rate with no per-message or per-endpoint fees. The page showed no prices when accessed. ([massient.com](https://massient.com/))
- When a subscription ends, the licensee keeps a perpetual right to versions released during the subscription. A current subscription is needed only for upgrades and support (§4.2, §4.3; FAQ). ([Massient licence](https://massient.com/license), [massient.com FAQ](https://massient.com/))

### 3. Free tier or community licence

- There is no free tier and no community licence. The agreement offers no free, non-commercial, or personal-use grant. ([Massient licence](https://massient.com/license))
- The vendor FAQ lists two discounts. Each may cover 100% of the licence fee, but neither includes commercial support. ([massient.com FAQ](https://massient.com/))
  - **Startup:** organisations with less than US$1M gross annual revenue.
  - **Nonprofit:** nonprofits with less than US$1M annual expenses.
- The FAQ does not say whether these discounts are automatic or require an application, how long they last, or whether individuals, open-source projects, or personal non-commercial projects are eligible. ([massient.com](https://massient.com/))
- One licence covers development, CI/CD, test, staging and production within its scope (FAQ). The key must be present on developer machines, CI agents, and test and staging environments. No unlicensed evaluation mode is documented. ([massient.com FAQ](https://massient.com/), [licence key configuration](https://masstransit.massient.com/configuration/license/))
- **Would this project qualify? Not determinable from primary sources.** The project has no revenue, so it would pass the startup revenue test if a single developer counts as an "organisation". However, the FAQ presents the discount as possible rather than guaranteed, the agreement is written for organisations, and no source addresses individuals or personal projects. Without the discount, a paid subscription is needed to run v9 anywhere, including locally and in the public demo.

### 4. Last open-source version and its support

- The last Apache 2.0 release is **8.5.12**, published 2026-10-21, with NuGet licence expression `Apache-2.0`. Every 8.x stable release carries `Apache-2.0`. ([NuGet registration](https://api.nuget.org/v3/registration5-gz-semver2/masstransit/page/8.5.5/9.1.0-develop.100.json))
- The public repository's LICENSE is Apache 2.0, and its README says the same. ([LICENSE](https://github.com/MassTransit/MassTransit/blob/develop/LICENSE), [README](https://github.com/MassTransit/MassTransit/blob/develop/README.md))
- v8 kept getting patch releases through 2026: 8.5.8 (Feb), 8.5.9 (Apr), 8.5.10 (Jun), 8.5.11 (30 Sep) and 8.5.12 (21 Oct). Some included fixes backported from v9. ([NuGet registration](https://api.nuget.org/v3/registration5-gz-semver2/masstransit/page/8.5.5/9.1.0-develop.100.json), [commits on develop](https://github.com/MassTransit/MassTransit/commits/develop))
- **End of support:** the vendor FAQ says support for v8 ends on 31 December 2026. ([massient.com FAQ](https://massient.com/)) The v9 agreement says v8 is not supported under it (§3). ([Massient licence](https://massient.com/license)) The public repository's SECURITY.md still lists 8.x as supported, gives no end date, and says only the current major version is supported. ([SECURITY.md](https://github.com/MassTransit/MassTransit/blob/develop/SECURITY.md)) No primary source says whether security fixes continue after 2026-12-31.

### 5. Runtime licence key

- **A key is required.** The docs say v9 requires a licence and that the key must be available at runtime wherever MassTransit code runs. ([licence key configuration](https://masstransit.massient.com/configuration/license/))
- The key is supplied through the `MT_LICENSE` or `MT_LICENSE_PATH` environment variables, or through `SetLicense` / `SetLicenseLocation` on the bus configurator. ([licence key configuration](https://masstransit.massient.com/configuration/license/))
- The key is validated locally, inside the process. There is no licence server or activation service. ([licence key configuration](https://masstransit.massient.com/configuration/license/))
- **Expired key:** MassTransit logs a warning and does not disable running services. ([licence key configuration](https://masstransit.massient.com/configuration/license/))
- The 9.0 change log entry says licence validation was added to bus configuration. ([change log](https://masstransit.massient.com/reference/change-log/))
- **Missing key: not stated by any primary source reached.** The docs do not say, and the v9 source is not public. See Open points.

## MediatR

### 1. Current major version and latest release

- The latest release is **15.0.0**, published on NuGet on 2026-11-12. The previous release was 14.3.0, on 2026-11-05. ([NuGet registration](https://api.nuget.org/v3/registration5-gz-semver2/mediatr/index.json), [NuGet MediatR 15.0.0](https://www.nuget.org/packages/MediatR/15.0.0))
- The GitHub release v15.0.0 (2026-11-12) moves the docs to Read the Docs, lets 0 disable two registration and timeout limits, and targets .NET 11 while dropping .NET 8 and 9. ([release v15.0.0](https://github.com/LuckyPennySoftware/MediatR/releases/tag/v15.0.0))
- The repository is `LuckyPennySoftware/MediatR`. The old `jbogard/MediatR` path returns a permanent redirect. ([repository](https://github.com/LuckyPennySoftware/MediatR), [GitHub API, old path](https://api.github.com/repos/jbogard/MediatR))

### 2. Licence of the current version

- From 13.0.0 onward, NuGet shows no SPDX expression for MediatR. Instead, the licence is a file inside the package. For 15.0.0 that file names RPL 1.5 and links to Lucky Penny's commercial agreement. ([NuGet registration](https://api.nuget.org/v3/registration5-gz-semver2/mediatr/index.json), [NuGet licence for 15.0.0](https://www.nuget.org/packages/MediatR/15.0.0/license))
- **Dual licence.** LICENSE.md, identical at tags v13.0.0 and v15.0.0, puts the code under RPL 1.5. Anyone who does not want to release their own source under RPL may use Lucky Penny's License Agreement instead. ([LICENSE.md at v15.0.0](https://github.com/LuckyPennySoftware/MediatR/blob/v15.0.0/LICENSE.md))
- **RPL 1.5** has been OSI-approved since 2009. It is strongly reciprocal: "Deploy" covers internal use and serving over a network, and excludes only internal research and personal use (§1.2, §1.11, §1.14). Source for deployed Extensions must be published under RPL within one month (§6, §6.1). ([OSI: RPL-1.5](https://opensource.org/license/rpl-1-5))
- **Commercial licence.** This is the Lucky Penny Software LLC Software License Agreement. Most pages give it as licence document version 2.0, and the document carries no date.
  - It applies to MediatR 13.0.0 and later (§1.3.1).
  - It offers Standard, Professional and Enterprise subscriptions (§2.15) and a Community License (§2.2, §4.2(g)).
  - Source: [Lucky Penny licence (PDF)](https://luckypennysoftware.com/license).
- Paid tiers are priced by number of developers, starting at US$499 a year when accessed. ([mediatr.io](https://mediatr.io/))

### 3. Free tier or community licence

- **The Community License is free**, with unlimited developers and deployments. ([mediatr.io](https://mediatr.io/))
- Eligibility under the agreement's §4.2(g) ([Lucky Penny licence](https://luckypennysoftware.com/license)):
  - Gross annual revenue under US$5M, or for a nonprofit, an annual budget under US$5M (§4.2(g)(3)(1)).
  - Never more than US$10M in outside capital (§4.2(g)(3)(2)).
  - Government and quasi-government agencies are not eligible (§4.2(g)(1)).
  - Universities may not use it for institutional software. Individual students and educators may use it for genuine educational purposes (§4.2(g)(3)(3)).
  - Individual developers may use it for any legal purpose, including commercial use (§4.2(g)(2)).
  - Lucky Penny decides eligibility and may ask for evidence (§4.2(g)(4), §4.2(g)(13)).
- The FAQ says the Community License is open to individuals as well as organisations that meet all the criteria. Sign-up is self-service with no approval. Keys are issued for 12 months, and eligibility is reconfirmed each year. ([Lucky Penny FAQ](https://luckypennysoftware.com/faq), [mediatr.io](https://mediatr.io/))
- **Non-production use is free under any tier.** Development, testing, staging and internal evaluation are allowed at no cost, as long as no end users use it in production (§4.4). ([Lucky Penny licence](https://luckypennysoftware.com/license)) The FAQ says no licence is needed for development, CI/CD, staging or QA. ([Lucky Penny FAQ](https://luckypennysoftware.com/faq))
- **Would this project qualify? Yes, on the published criteria.** It is one developer with no revenue and no outside capital, and is neither a government body nor a university. Two caveats:
  - The public read-only demo is probably "Production Use", which §2.17 defines as use by end users other than for internal development and testing. If so, the demo needs a key, and a free Community key would cover it.
  - The agreement's preamble says only legal entities may enter it and that individual users get no licence. That conflicts with §2.2, §4.2(g)(2) and the FAQ (see Open points).

### 4. Last open-source version and its support

- The last Apache 2.0 release is **12.5.0**, published 2025-04-01. Its LICENSE file is Apache 2.0. 13.0.0 (2025-07-02) is the first release under the dual licence. ([NuGet registration](https://api.nuget.org/v3/registration5-gz-semver2/mediatr/index.json), [LICENSE at v12.5.0](https://github.com/LuckyPennySoftware/MediatR/blob/v12.5.0/LICENSE))
- No 12.x version has been released since 12.5.0. ([NuGet version list](https://api.nuget.org/v3-flatcontainer/mediatr/index.json))
- Versions before 13.0.0 may be used indefinitely under their original licences. Lucky Penny gives them no support, security updates, warranty or indemnity (§1.3.2). ([Lucky Penny licence](https://luckypennysoftware.com/license)) The FAQ says the same for older MIT and Apache 2.0 versions. ([Lucky Penny FAQ](https://luckypennysoftware.com/faq)) There is no end-of-life date, because the 12.x line receives no fixes at all.

### 5. Runtime licence key

- The key can be set in code through `cfg.LicenseKey`, `cfg.LicenseKeyFactory` or `Mediator.LicenseKey`, or through the `MEDIATR_LICENSE_KEY` or `LUCKYPENNY_LICENSE_KEY` environment variables. ([README at v15.0.0](https://github.com/LuckyPennySoftware/MediatR/blob/v15.0.0/README.md))
- **Missing key: only a warning is logged.** At tag v15.0.0, `LicenseValidator` logs a warning and returns, with no exception. The warning says running without a key is allowed for development and testing, and that production requires a licence. ([LicenseValidator.cs at v15.0.0](https://github.com/LuckyPennySoftware/MediatR/blob/v15.0.0/src/MediatR/Licensing/LicenseValidator.cs)) The warning can be silenced by filtering the `LuckyPennySoftware.MediatR.License` log category. ([README](https://github.com/LuckyPennySoftware/MediatR/blob/v15.0.0/README.md))
- **Expired key:** warnings are logged for a 30-day grace period, then errors. Nothing is blocked. ([README](https://github.com/LuckyPennySoftware/MediatR/blob/v15.0.0/README.md), [LicenseValidator.cs](https://github.com/LuckyPennySoftware/MediatR/blob/v15.0.0/src/MediatR/Licensing/LicenseValidator.cs)) The FAQ confirms that missing, expired or invalid keys cause no runtime limits. ([Lucky Penny FAQ](https://luckypennysoftware.com/faq))
- Validation is self-contained, with no licence server. ([mediatr.io](https://mediatr.io/))

## Sources

All accessed 2026-11-25.

MassTransit:
- NuGet version list: https://api.nuget.org/v3-flatcontainer/masstransit/index.json
- NuGet registration index: https://api.nuget.org/v3/registration5-gz-semver2/masstransit/index.json
- NuGet registration page (8.5.5 to 9.1.0-develop.100): https://api.nuget.org/v3/registration5-gz-semver2/masstransit/page/8.5.5/9.1.0-develop.100.json
- NuGet registration page (9.2.4 to 9.3.1-develop.244): https://api.nuget.org/v3/registration5-gz-semver2/masstransit/page/9.2.4/9.3.1-develop.244.json
- NuGet package page, 9.3.0: https://www.nuget.org/packages/MassTransit/9.3.0
- Massient licence agreement: https://massient.com/license
- Massient site (pricing, discounts, FAQ): https://massient.com/
- masstransit.io (redirects to masstransit.massient.com): https://masstransit.io/
- Vendor docs home: https://masstransit.massient.com/
- Licence key configuration: https://masstransit.massient.com/configuration/license/
- Change log: https://masstransit.massient.com/reference/change-log/
- Support page: https://masstransit.massient.com/reference/support/
- Upgrade history: https://masstransit.massient.com/reference/upgrade-history/
- Public repository README: https://github.com/MassTransit/MassTransit/blob/develop/README.md
- Public repository LICENSE: https://github.com/MassTransit/MassTransit/blob/develop/LICENSE
- Public repository SECURITY.md: https://github.com/MassTransit/MassTransit/blob/develop/SECURITY.md
- Public repository commits on develop: https://github.com/MassTransit/MassTransit/commits/develop
- GitHub releases API (empty): https://api.github.com/repos/MassTransit/MassTransit/releases
- GitHub API for the v9 source repository (404): https://api.github.com/repos/Massient/MassTransit

MediatR:
- NuGet version list: https://api.nuget.org/v3-flatcontainer/mediatr/index.json
- NuGet registration index: https://api.nuget.org/v3/registration5-gz-semver2/mediatr/index.json
- NuGet package page, 15.0.0: https://www.nuget.org/packages/MediatR/15.0.0
- NuGet licence file, 15.0.0: https://www.nuget.org/packages/MediatR/15.0.0/license
- LICENSE.md at v15.0.0: https://github.com/LuckyPennySoftware/MediatR/blob/v15.0.0/LICENSE.md
- LICENSE at v12.5.0: https://github.com/LuckyPennySoftware/MediatR/blob/v12.5.0/LICENSE
- README at v15.0.0: https://github.com/LuckyPennySoftware/MediatR/blob/v15.0.0/README.md
- LicenseValidator.cs at v15.0.0: https://github.com/LuckyPennySoftware/MediatR/blob/v15.0.0/src/MediatR/Licensing/LicenseValidator.cs
- GitHub release v15.0.0: https://github.com/LuckyPennySoftware/MediatR/releases/tag/v15.0.0
- GitHub API, old repository path: https://api.github.com/repos/jbogard/MediatR
- Lucky Penny Software License Agreement (PDF, version 2.0): https://luckypennysoftware.com/license
- Lucky Penny FAQ: https://luckypennysoftware.com/faq
- mediatr.io (pricing, Community eligibility): https://mediatr.io/
- OSI, Reciprocal Public License 1.5: https://opensource.org/license/rpl-1-5

## Open points

1. **MassTransit v9 with no key configured.** The vendor docs do not say what happens, and the v9 source is private. Third-party GitHub pull requests and READMEs (not primary sources, so not relied on here) report a `ConfigurationException` when the bus starts without a licence. To confirm, start a throwaway app on MassTransit 9.3.0 with no key, or ask the vendor.
2. **Massient startup discount for an individual.** No primary source says whether a single developer's non-commercial project counts as an "organisation" under US$1M revenue, whether the discount needs an application, or how long it lasts.
3. **MassTransit v8 security fixes after 2026-12-31.** The vendor says only that support ends on that date. The public repository's SECURITY.md has not been updated with an end date.
4. **MassTransit v9 prices** were not shown on massient.com when accessed.
5. **Individuals under Lucky Penny's agreement.** The preamble says only legal entities may enter it and that individual users get no licence. §2.2, §4.2(g)(2), the FAQ and mediatr.io all say individuals may hold a Community License. The two have not been reconciled.
6. **Community licence term.** §4.2(g)(9) says Community licences need no renewal while the holder stays eligible. The FAQ says keys are issued for 12 months and eligibility is reconfirmed yearly. These are probably consistent (the licence continues, the key is reissued each year), but no source says so explicitly.
7. **Whether the public read-only demo is "Production Use".** This is a reading of §2.17 of Lucky Penny's agreement. Neither the FAQ nor the agreement mentions demos.
8. **Whether the RPL 1.5 option would reach this project's code.** That depends on whether an application calling an unmodified MediatR is a "Derivative Work" under RPL §1.3. This was not resolved.
9. **Lucky Penny licence document version.** The PDF has no date, and its footer says version 2.0 on the main pages but version 1.0 on the schedule pages (17 and 18).
