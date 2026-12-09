---
title: "review"
status: draft
---

# review（草稿）

> 说明：本文档为前期评审草稿（Draft），仅记录项目审视与重构基线参考，尚未进入正式需求冻结阶段。

## 1. Goals (目标)

审视一下这个项目，有哪些可以改进的地方？

## 2. Non-Goals (非目标)

- TBD

## 3. Interfaces & Design (接口与设计)

- TBD

## 4. Atomic Task Checklist (原子任务清单)

- [ ] T1: TBD

## 5. Acceptance Criteria (验收标准)

1. `dotnet run --project tests/PiaoMate.Tests` exits with code `0`.
2. `dotnet build src -c Release -o build/out` exits with code `0`.
3. `git status --porcelain` returns empty output (working tree clean; no real invoices, company names, or tax IDs committed).
