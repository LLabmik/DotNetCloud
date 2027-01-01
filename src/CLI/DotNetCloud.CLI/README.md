# DotNetCloud.CLI

> **Purpose:** Command-line interface (`dotnetcloud`) — administration, migration, and management tool for the DotNetCloud platform
> **Type:** Console Application
> **Target Framework:** net10.0

## Overview

`DotNetCloud.CLI` is the `dotnetcloud` command-line tool used for platform administration. It provides commands for running database migrations across all modules, generating TLS certificates, managing telemetry, and performing system-level operations. Built with `System.CommandLine`, it supports nested subcommands with full `--help` documentation.

## Key Features

- **Database Migrations** — `dotnetcloud migrate` runs pending EF Core migrations across all modules (Core + all 14 module Data projects, with SQL Server migrations in Migrations/SqlServer/ subdirectories)
- **TLS Certificate Management** — Generate and manage SSL/TLS certificates via Certes (Let's Encrypt ACME client)
- **Telemetry** — OpenTelemetry configuration and export
- **System Administration** — Configuration management and system health checks
- **Command-Line Help** — Full `--help` for all commands and subcommands via `System.CommandLine`

## Projects This Interacts With

### Direct Dependencies (Core)

- `DotNetCloud.Core` — Core interfaces
- `DotNetCloud.Core.Data` — Core data access and EF Core setup
- `DotNetCloud.Core.Server` — Server infrastructure and DbContext schema coordination
- `DotNetCloud.Core.ServiceDefaults` — Logging configuration
- `DotNetCloud.Admin.Operations` — Shared allowlist and execution engine for the administration operations (`module list/info/verify/start/stop/restart/rollback`, `logs tail`, version, service status). The CLI is a thin `System.CommandLine` front end over it; the core's privileged `IAdminOperations` capability calls the same library in-process for the AI assistant's admin mode.

### Direct Dependencies (Module Data Assemblies — all 15)

Every module's `.Data` project is referenced for runtime migration discovery and execution.
SQL Server migrations live in `Migrations/SqlServer/` subdirectories within each `.Data` project.

### Dependent Projects

- (None — this is a leaf application project)

## Key Files

| File              | Purpose                                                |
| ----------------- | ------------------------------------------------------ |
| `Program.cs`      | CLI entry point: command registration and DI setup     |
| `Commands/`       | Command implementations (migrate, cert, etc.)          |
| `Infrastructure/` | Shared CLI infrastructure (logging, DI, configuration) |
