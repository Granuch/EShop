"use client";

import { useActionState, useId, useState } from "react";
import { FieldError, FormMessage } from "@/components/Admin/formMessage";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { formKey, IDLE, type FormState } from "@/lib/admin/forms";
import { canGrant, isPermission } from "@/lib/admin/permissions";
import type { Permission } from "@/lib/admin/types/common";
import PermissionPicker from "./permissionPicker";

type Action = (state: FormState, formData: FormData) => Promise<FormState>;

type FieldSpec = { name: string; label: string; initial?: string; hint?: string } & React.ComponentProps<"input">;

/**
 * A small form of plain text fields with one submit button. A successful create clears the fields; an edit keeps
 * the saved values (the page re-renders them as `initial`). `children` adds inputs of another kind below the fields.
 */
function SimpleForm({ action, fields, submit, ariaLabel, clearOnSuccess, children }: {
  action: Action;
  fields: FieldSpec[];
  submit: string;
  ariaLabel: string;
  clearOnSuccess?: boolean;
  children?: (state: FormState) => React.ReactNode;
}) {
  const [state, formAction, pending] = useActionState(action, IDLE);
  const id = useId();
  return (
    <form key={formKey(state)} action={formAction} className="space-y-3" aria-label={ariaLabel}>
      {fields.map(({ name, label, initial, hint, ...input }) => (
        <div key={name} className="space-y-1.5">
          <Label htmlFor={`${id}-${name}`}>{label}</Label>
          <Input
            id={`${id}-${name}`}
            name={name}
            defaultValue={
              state.status === "error"
                ? (state.values?.[name] ?? "")
                : state.status === "ok" && clearOnSuccess
                  ? ""
                  : (initial ?? "")
            }
            aria-invalid={state.fieldErrors?.[name]?.length ? true : undefined}
            aria-describedby={state.fieldErrors?.[name]?.length ? `${name}-error` : undefined}
            {...input}
          />
          {hint && <p className="text-xs text-muted-foreground">{hint}</p>}
          <FieldError name={name} state={state} />
        </div>
      ))}
      {children?.(state)}
      <FormMessage state={state} />
      <Button type="submit" variant="outline" disabled={pending}>
        {pending ? "Saving…" : submit}
      </Button>
    </form>
  );
}

/** The ticks of a refused form, as the actions echo them back, without those whose box is locked by now. */
function refusedTicks(value: string | undefined, held: Permission[]): Permission[] {
  return (value ?? "").split(" ").filter(isPermission).filter((permission) => canGrant(held, permission));
}

export function CreateRoleForm({ action, held }: { action: Action; held: Permission[] }) {
  return (
    <SimpleForm
      action={action}
      ariaLabel="New role"
      submit="Create role"
      clearOnSuccess
      fields={[
        { name: "name", label: "Name", required: true, maxLength: 256, hint: "Letters, digits, spaces, _ and -. It cannot be renamed later." },
        { name: "description", label: "Description (optional)", maxLength: 250 },
      ]}
    >
      {(state) => (
        <>
          <PermissionPicker
            held={held}
            initial={state.status === "error" ? refusedTicks(state.values?.permissions, held) : []}
            invalid={Boolean(state.fieldErrors?.permissions?.length)}
          />
          <FieldError name="permissions" state={state} />
        </>
      )}
    </SimpleForm>
  );
}

/**
 * The permissions of one role. The boxes and `version` always come from the same read of the role: when the stored set
 * changes under an open page, the form starts over with the new one. Otherwise old boxes could be saved with a new
 * version, and Identity could not tell that they undo someone else's change.
 */
export function RolePermissionsForm({ action, roleName, permissions, version, held, onlyFromThisRole }: {
  action: Action;
  roleName: string;
  permissions: Permission[];
  version: string;
  /** What the operator holds. */
  held: Permission[];
  /** What the operator would lose themselves by clearing it here. Asked about first: they could not give it back. */
  onlyFromThisRole: Permission[];
}) {
  const [state, formAction, pending] = useActionState(action, IDLE);
  const [asking, setAsking] = useState(false);
  const [losing, setLosing] = useState<Permission[]>([]);
  const formId = useId();
  // A refused save keeps its ticks, unless the role has changed since.
  const refused = state.status === "error" && state.values?.version === version ? state.values.permissions : undefined;

  function confirmOwnLoss(event: React.FormEvent<HTMLFormElement>) {
    const { submitter } = event.nativeEvent as SubmitEvent;
    if (submitter?.hasAttribute("data-confirmed")) {
      // Closed here and not on the click: the button must still be in the page when it submits the form.
      setAsking(false);
      return;
    }
    const kept = new FormData(event.currentTarget).getAll("permissions");
    const lost = onlyFromThisRole.filter((permission) => !kept.includes(permission));
    if (lost.length === 0) return;
    event.preventDefault();
    setLosing(lost);
    setAsking(true);
  }

  return (
    <>
      <form
        key={`${formKey(state)}:${permissions.join(" ")}`}
        id={formId}
        action={formAction}
        onSubmit={confirmOwnLoss}
        className="space-y-4"
        aria-label={`Permissions of ${roleName}`}
      >
        <input type="hidden" name="version" value={version} />
        <PermissionPicker
          held={held}
          initial={refused === undefined ? permissions : refusedTicks(refused, held)}
          invalid={Boolean(state.fieldErrors?.permissions?.length)}
        />
        <p className="text-xs text-muted-foreground">Members get a change within 15 minutes, or at once after they sign in again.</p>
        <FieldError name="permissions" state={state} />
        <FormMessage state={state} />
        <Button type="submit" disabled={pending}>
          {pending ? "Saving…" : "Save permissions"}
        </Button>
      </form>
      <AlertDialog open={asking} onOpenChange={setAsking}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Take this away from yourself too?</AlertDialogTitle>
            <AlertDialogDescription>
              {`You are a member of ${roleName}, and only this role gives you ${losing.join(", ")}. You cannot give back what you no longer hold: someone who still holds it has to.`}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction type="submit" form={formId} variant="destructive" data-confirmed="">
              Save anyway
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </>
  );
}

export function DescriptionForm({ action, description }: { action: Action; description: string }) {
  return (
    <SimpleForm
      action={action}
      ariaLabel="Edit description"
      submit="Save description"
      fields={[{ name: "description", label: "Description", maxLength: 250, initial: description, hint: "Empty clears it." }]}
    />
  );
}

export function AddMemberForm({ action }: { action: Action }) {
  return (
    <SimpleForm
      action={action}
      ariaLabel="Add member"
      submit="Add member"
      clearOnSuccess
      fields={[{ name: "email", label: "User's email", type: "email", required: true, maxLength: 256 }]}
    />
  );
}
