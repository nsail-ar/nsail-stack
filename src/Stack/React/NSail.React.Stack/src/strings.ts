// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import type { EnumType } from "./descriptors";
import type { Issue, Problem } from "./problems";
import mudBase from "../../../Components/NSail.Components.Mud/strings.json";
import mudEs from "../../../Components/NSail.Components.Mud/strings.es.json";

// The Stack's own sentences (Common.*, Actions.*, Problems.*) are the Blazor components'
// catalog, read from the very files NSail.Components.Mud embeds: one string in one file, whichever
// renderer draws it.
const stackCatalogs: Record<string, Record<string, string>> = { en: mudBase, es: { ...mudBase, ...mudEs } };

export function stackStrings(language: string): Record<string, string> {
  return stackCatalogs[language] ?? stackCatalogs[language.split("-")[0].toLowerCase()] ?? stackCatalogs.en;
}

const token = /{([A-Za-z0-9_]+)}/g;

function fill(text: string, args?: Record<string, string> | null): string {
  if (!args) {
    return text;
  }

  return text.replace(token, (whole, name: string) => (name in args ? args[name] : whole));
}

// A day the calendar has, written as ISO: a date that rolls over (February 30) is not one.
function isDay(text: string): boolean {
  const date = new Date(`${text}T00:00:00Z`);

  return /^\d{4}-\d\d-\d\d$/.test(text) && !Number.isNaN(date.getTime()) && date.toISOString().startsWith(text);
}

// The date field's short date: the language's order with day and month padded to two. A
// calendar date carries no zone; read as UTC midnight it cannot slide a day.
function shortDate(day: string, language: string): string {
  return new Date(`${day}T00:00:00Z`).toLocaleDateString(language, { day: "2-digit", month: "2-digit", year: "numeric", timeZone: "UTC" });
}

// An invariant decimal ("-30.00") written with the language's decimal separator.
function decimalSeparator(language: string): string {
  return new Intl.NumberFormat(language).formatToParts(1.1).find((part) => part.type === "decimal")?.value ?? ".";
}

/** StringManager, for the browser: a missing key renders as the key itself (or the fallback
 * given), so an untranslated string is visible instead of guessed. */
export class Strings {
  readonly language: string;
  readonly #entries: Record<string, string>;

  constructor(language: string, entries: Record<string, string>) {
    this.language = language;
    this.#entries = entries;
  }

  translate(key: string, fallback?: string): string {
    return this.#entries[key] ?? fallback ?? key;
  }

  /** Named ({name}) or positional ({0}) tokens filled from the arguments. */
  format(key: string, args: Record<string, string> | readonly string[]): string {
    const named = Array.isArray(args) ? Object.fromEntries(args.map((value, index) => [String(index), value])) : (args as Record<string, string>);

    return fill(this.translate(key), named);
  }

  count(key: string, count: number): string {
    const plural = count !== 1 ? this.#entries[`${key}.Plural`] : undefined;

    return fill(plural ?? this.translate(key), { "0": String(count), count: String(count) });
  }

  enumValue(type: EnumType, value: string | null | undefined): string {
    if (value === null || value === undefined) {
      return "";
    }

    return this.translate(`${type.key}.${value}`, value);
  }

  /** "Problems.{Code}.{Source}", then "Problems.{Code}Between" when both bounds travel, then "Problems.{Code}", then the message the sender wrote; the
   * entity argument is a key and resolves to its label first, the at argument
   * (ISO 8601 UTC) to the reader's own date and time, the dates argument (ISO dates joined by
   * ", ") to the reader's short date, an invariant decimal to the reader's separator. */
  issue(issue: Issue): string {
    const scoped = issue.source ? this.#entries[`Problems.${issue.code}.${issue.source}`] : undefined;
    const bounded = issue.arguments?.from !== undefined && issue.arguments?.to !== undefined
      ? this.#entries[`Problems.${issue.code}Between`]
      : undefined;
    const text = scoped ?? bounded ?? this.#entries[`Problems.${issue.code}`] ?? issue.message;
    const args = issue.arguments ? { ...issue.arguments } : null;

    if (args?.entity) {
      args.entity = this.translate(args.entity, args.entity.slice(args.entity.lastIndexOf(".") + 1));
    }

    if (args?.at && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$/.test(args.at)) {
      args.at = new Date(args.at).toLocaleString(this.language, { dateStyle: "short", timeStyle: "short" });
    }

    const days = args?.dates?.split(", ");

    if (args && days?.every(isDay)) {
      args.dates = days.map((day) => shortDate(day, this.language)).join(", ");
    }

    if (args) {
      const separator = decimalSeparator(this.language);

      for (const [name, value] of Object.entries(args)) {
        if (!["entity", "at", "dates", "value", "id"].includes(name) && /^-?\d+\.\d+$/.test(value)) {
          args[name] = value.replace(".", separator);
        }
      }
    }

    return fill(text, args);
  }

  problem(problem: Problem): string {
    return this.translate(`Problems.${problem.code}.Title`, problem.title);
  }
}
