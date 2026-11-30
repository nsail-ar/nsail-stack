// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

import { useId, useState } from "react";
import IconButton from "@mui/material/IconButton";
import InputAdornment from "@mui/material/InputAdornment";
import TextField from "@mui/material/TextField";
import { memberOf, type Field, useStrings } from "@nsail/stack";
import { useFormContext } from "./form";
import { NsIcon } from "./icon";
import { refusals } from "./refusals";

// Material Symbols `visibility` and `visibility_off`, the glyphs NsIcons gives the Blazor twin.
const visibility =
  "M599-361q49-49 49-119t-49-119q-49-49-119-49t-119 49q-49 49-49 119t49 119q49 49 119 49t119-49Zm-187-51q-28-28-28-68t28-68q28-28 68-28t68 28q28 28 28 68t-28 68q-28 28-68 28t-68-28ZM220-270.5Q103-349 48-480q55-131 172-209.5T480-768q143 0 260 78.5T912-480q-55 131-172 209.5T480-192q-143 0-260-78.5ZM480-480Zm207 158q95-58 146-158-51-100-146-158t-207-58q-112 0-207 58T127-480q51 100 146 158t207 58q112 0 207-58Z";
const visibilityOff =
  "m637-425-62-62q4-38-23-65.5T487-576l-62-62q13-5 27-7.5t28-2.5q70 0 119 49t49 119q0 14-2.5 28t-8.5 27Zm133 133-52-52q36-28 65.5-61.5T833-480q-49-101-144.5-158.5T480-696q-26 0-51 3t-49 10l-58-58q38-15 77.5-21t80.5-6q143 0 261.5 77.5T912-480q-22 57-58.5 103.5T770-292Zm-2 202L638-220q-38 14-77.5 21t-80.5 7q-143 0-261.5-77.5T48-480q22-57 58-104t84-85L90-769l51-51 678 679-51 51ZM241-617q-35 28-65 61.5T127-480q49 101 144.5 158.5T480-264q26 0 51-3.5t50-9.5l-45-45q-14 5-28 7.5t-28 2.5q-70 0-119-49t-49-119q0-14 3.5-28t6.5-28l-81-81Zm287 89Zm-96 96Z";

export interface NsPasswordFieldProps<T> {
  name: keyof T & string;
  /** What the screen asks of a password manager: fill a stored one on a sign-in, save a new one
   * where one is set. */
  autoComplete: "current-password" | "new-password";
  autoFocus?: boolean;
  /** A string key replacing the one the field's own key derives. */
  label?: string;
}

/** A string member of the form's message typed masked, in NsField's box, with a control at its end
 * that shows and hides what was typed. */
export function NsPasswordField<T>({ name, autoComplete, autoFocus, label }: NsPasswordFieldProps<T>) {
  const form = useFormContext<T>();
  const strings = useStrings();
  const id = useId();
  const [revealed, setRevealed] = useState(false);
  const field: Field = form.message.fields[name];
  const value = (form.value as Record<string, unknown>)[name];
  const issues = form.issues(name);
  const shown = value === null || value === undefined ? "" : String(value);

  return (
    <TextField
      id={id}
      name={name}
      autoFocus={autoFocus}
      fullWidth
      type={revealed ? "text" : "password"}
      autoComplete={autoComplete}
      label={strings.translate(label ?? field.key, memberOf(field))}
      error={issues.length > 0}
      required={field.required}
      helperText={refusals(id, issues, strings)}
      value={shown}
      onChange={(event) => {
        const raw = event.target.value;

        form.set(name, (raw === "" && field.nullable ? null : raw) as T[keyof T & string]);
      }}
      slotProps={{
        formHelperText: { component: "div" } as object,
        inputLabel: { shrink: true },
        htmlInput: { maxLength: field.maxLength, minLength: field.minLength },
        // Only what is typed is revealed, so the control comes with the first character.
        input: {
          endAdornment: shown !== "" && (
            <InputAdornment position="end">
              <IconButton edge="end" aria-label={strings.translate(revealed ? "Components.NsPasswordField.Hide" : "Components.NsPasswordField.Show")} onClick={() => setRevealed(!revealed)}>
                <NsIcon icon={revealed ? visibilityOff : visibility} />
              </IconButton>
            </InputAdornment>
          ),
        },
      }}
    />
  );
}
