import { useState } from "react";
import { generateTempPassword } from "../lib/generatePassword";
import { Button } from "./ui/button";
import { Input } from "./ui/input";

export interface TempPasswordFieldProps {
  id: string;
  label?: string;
  value: string;
  onChange: (value: string) => void;
  disabled?: boolean;
}

export function TempPasswordField({
  id,
  label = "Temporary password",
  value,
  onChange,
  disabled = false
}: TempPasswordFieldProps) {
  const [isVisible, setIsVisible] = useState(false);

  function handleGenerate() {
    onChange(generateTempPassword());
    setIsVisible(true);
  }

  return (
    <div className="flex flex-col gap-1.5">
      <label htmlFor={id} className="text-sm font-medium text-[var(--md-sys-color-on-surface)]">
        {label}
      </label>
      <div className="flex items-center gap-2">
        <div className="relative flex-1">
          <Input
            id={id}
            name={id}
            type={isVisible ? "text" : "password"}
            autoComplete="new-password"
            value={value}
            onChange={(event) => onChange(event.target.value)}
            disabled={disabled}
            className="pr-12"
          />
          <button
            type="button"
            aria-label={isVisible ? "Hide password" : "Show password"}
            onClick={() => setIsVisible((prev) => !prev)}
            disabled={disabled}
            className="absolute inset-y-0 right-0 flex w-11 items-center justify-center rounded-r text-[var(--md-sys-color-on-surface-variant)] hover:bg-[var(--md-sys-color-surface-container-high)] cursor-pointer focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-[var(--md-sys-color-primary)] disabled:opacity-50"
          >
            <span className="material-symbols-rounded text-base" aria-hidden="true">
              {isVisible ? "visibility_off" : "visibility"}
            </span>
          </button>
        </div>
        <Button variant="outline" onClick={handleGenerate} disabled={disabled}>
          Generate
        </Button>
      </div>
      <p className="text-xs text-[var(--md-sys-color-on-surface-variant)]">
        8-128 characters with uppercase, lowercase, and a digit.
      </p>
    </div>
  );
}
