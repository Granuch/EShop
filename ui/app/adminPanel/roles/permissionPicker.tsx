"use client";

import { useId, useState } from "react";
import { errorId } from "@/components/Admin/formMessage";
import { canGrant, PERMISSION_GROUPS, withPermission } from "@/lib/admin/permissions";
import type { Permission } from "@/lib/admin/types/common";
import { cn } from "@/lib/utils";

/**
 * The 15 permissions as checkboxes named `permissions`, grouped by area. A write ticks its read and a read clears its
 * writes, so the set is always one that Identity accepts. A box the operator may not give out is disabled; a browser
 * leaves disabled boxes out of the form, which is right here, because such a box is empty unless `locked` is set.
 */
export default function PermissionPicker({ held, initial, locked = false, invalid = false }: {
  /** What the operator holds: nobody gives out more. */
  held: Permission[];
  initial: readonly Permission[];
  /** Nothing can be changed: the boxes only show what the role has. */
  locked?: boolean;
  invalid?: boolean;
}) {
  const [ticked, setTicked] = useState<readonly Permission[]>(initial);
  const id = useId();
  const someWithheld = !locked && PERMISSION_GROUPS.some(({ items }) => items.some(({ permission }) => !canGrant(held, permission)));

  return (
    <div className="@container space-y-4">
      <div className="grid gap-4 @xl:grid-cols-2">
        {PERMISSION_GROUPS.map(({ area, items }) => (
          <fieldset key={area} className="min-w-0 space-y-2" aria-describedby={invalid ? errorId("permissions") : undefined}>
            <legend className="text-sm font-medium">{area}</legend>
            {items.map(({ permission, grants }) => {
              const disabled = locked || !canGrant(held, permission);
              return (
                <label key={permission} className={cn("flex items-start gap-2 text-sm", disabled && "cursor-not-allowed")}>
                  <input
                    type="checkbox"
                    name="permissions"
                    value={permission}
                    checked={ticked.includes(permission)}
                    disabled={disabled}
                    onChange={(event) => setTicked(withPermission(ticked, permission, event.target.checked))}
                    aria-labelledby={`${id}-${permission}`}
                    aria-describedby={`${id}-${permission}-grants`}
                    className="mt-0.5 size-4 shrink-0 accent-primary"
                  />
                  <span className="min-w-0">
                    <span id={`${id}-${permission}`} className={cn("font-mono text-xs", disabled && !locked && "text-muted-foreground")}>
                      {permission}
                    </span>
                    <span id={`${id}-${permission}-grants`} className="block text-xs text-muted-foreground">
                      {grants}
                    </span>
                  </span>
                </label>
              );
            })}
          </fieldset>
        ))}
      </div>
      {!locked && (
        <p className="text-xs text-muted-foreground">
          A permission to change something needs the one to read it, so they are ticked together.
          {someWithheld && " You can only give out what you hold yourself; the other boxes are locked."}
        </p>
      )}
    </div>
  );
}
