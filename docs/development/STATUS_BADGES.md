# Status Badges

> Reference for embedding CI/CD, build, and coverage status badges in project documentation.

---

## Available Badges

### Build & Test Pipeline

The main CI workflow runs on pull requests to `main` (and manual dispatch). It runs the build,
unit tests with coverage, multi-database integration tests (PostgreSQL, SQL Server), the browser
extension checks, the module package fixture, and the optional-module build/test.

```markdown
![Build & Test](https://github.com/LLabmik/DotNetCloud/actions/workflows/build-test.yml/badge.svg?branch=main)
```

**Preview:**
![Build & Test](https://github.com/LLabmik/DotNetCloud/actions/workflows/build-test.yml/badge.svg?branch=main)

### Release Pipeline

Triggered on version tags (`v*`). Builds, tests, publishes self-contained binaries.

```markdown
![Release](https://github.com/LLabmik/DotNetCloud/actions/workflows/release.yml/badge.svg)
```

**Preview:**
![Release](https://github.com/LLabmik/DotNetCloud/actions/workflows/release.yml/badge.svg)

---

## Project Metadata Badges

### License

```markdown
![License](https://img.shields.io/github/license/LLabmik/DotNetCloud)
```

### .NET Version

```markdown
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)
```

### Version

```markdown
![Version](https://img.shields.io/badge/version-0.7.5-blue)
```

---

## Usage in README

Add badges to the top of `README.md` inside the centered header block:

```markdown
<p align="center">
  <a href="https://github.com/LLabmik/DotNetCloud/actions/workflows/build-test.yml">
    <img src="https://github.com/LLabmik/DotNetCloud/actions/workflows/build-test.yml/badge.svg?branch=main" alt="Build & Test" />
  </a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet" alt=".NET 10" />
  <img src="https://img.shields.io/github/license/LLabmik/DotNetCloud" alt="License" />
  <img src="https://img.shields.io/badge/version-0.7.5-blue" alt="Version" />
</p>
```

---

## Badge Health Reference

| Badge | Source | Updates On |
|---|---|---|
| Build & Test | GitHub Actions `build-test.yml` | PR to main, manual dispatch |
| Release | GitHub Actions `release.yml` | Version tag push |
| License | GitHub repo metadata | Repo settings change |
| .NET version | Static (shields.io) | Manual update on .NET upgrade |
| Version | Static (shields.io) | Manual update on release |

---

## Adding Coverage Badge

When code coverage reporting is configured (e.g., via Codecov or Coveralls), add:

```markdown
![Coverage](https://codecov.io/gh/LLabmik/DotNetCloud/branch/main/graph/badge.svg)
```

This requires the Codecov GitHub App or a Coveralls integration to be configured in the CI pipeline.
