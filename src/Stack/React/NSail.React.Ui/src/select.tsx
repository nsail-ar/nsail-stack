// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import { useId } from "react";
import TextField from "@mui/material/TextField";
import { memberOf, type Field, useStrings } from "@nsail/stack";
import { useFormContext } from "./form";
import { refusals } from "./refusals";

export interface NsEnumSelectProps<TValue extends string> {
  /** A member whose kind is enum: its key labels the select, its values are the options. */
  field: Field;
  value: TValue | null | undefined;
  onChange: (value: TValue | null) => void;
  /** A string key: what "no value" reads as, offered when the member is nullable. */
  none?: string;
}

/** A filter or a pick over an enum member, outside a form: the options and their words come
 * from the descriptor, so the page never lists them itself. */
export function NsEnumSelect<TValue extends string>({ field, value, onChange, none = "Common.All" }: NsEnumSelectProps<TValue>) {
  const strings = useStrings();

  if (!field.enum) {
    throw new Error(`${field.key} is not an enum member.`);
  }

  const type = field.enum;

  return (
    <TextField
      select
      size="small"
      value={value ?? ""}
      onChange={(event) => onChange((event.target.value || null) as TValue | null)}
      slotProps={{ select: { native: true }, htmlInput: { "aria-label": strings.translate(field.key) } }}
    >
      {(field.nullable || value === null || value === undefined) && (
        <option value="">{field.nullable ? strings.translate(none) : ""}</option>
      )}
      {type.values.map((option) => (
        <option key={option} value={option}>
          {strings.enumValue(type, option)}
        </option>
      ))}
    </TextField>
  );
}

/** One choice of an NsSelect: `text` is data in hand (a product's name), never a sentence. */
export interface SelectOption {
  value: string;
  text: string;
}

export interface NsSelectProps<T> {
  name: keyof T & string;
  options: readonly SelectOption[];
  /** A string key replacing the one the field's own key derives. */
  label?: string;
}

/** One member of the form's message picked among options the page hands it, in the same field
 * box as NsField: the label is the member's key, the refusals land under it. */
export function NsSelect<T>({ name, options, label }: NsSelectProps<T>) {
  const form = useFormContext<T>();
  const strings = useStrings();
  const id = useId();
  const field: Field = form.message.fields[name];
  const value = (form.value as Record<string, unknown>)[name] as string | null | undefined;
  const issues = form.issues(name);

  return (
    <TextField
      select
      id={id}
      name={name}
      fullWidth
      label={strings.translate(label ?? field.key, memberOf(field))}
      error={issues.length > 0}
      required={field.required}
      helperText={refusals(id, issues, strings)}
      value={value ?? ""}
      onChange={(event) => {
        const raw = event.target.value;

        form.set(name, (raw === "" ? (field.nullable ? null : undefined) : raw) as T[keyof T & string]);
      }}
      slotProps={{ formHelperText: { component: "div" } as object, inputLabel: { shrink: true }, select: { native: true } }}
    >
      {(field.nullable || value === null || value === undefined) && <option value="" />}
      {options.map((option) => (
        <option key={option.value} value={option.value}>
          {option.text}
        </option>
      ))}
    </TextField>
  );
}
