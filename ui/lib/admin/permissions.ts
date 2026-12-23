import type { Permission } from "@/lib/admin/types/common";

/** The 15 permissions, in the order Identity lists them (conventions §5). */
export const PERMISSIONS: readonly Permission[] = [
  "catalog.read", "catalog.write",
  "orders.read", "orders.write",
  "payments.read", "payments.write", "payments.refund",
  "users.read", "users.manage", "roles.manage",
  "notifications.read", "notifications.manage",
  "baskets.read", "audit.read", "system.manage",
];

export function isPermission(value: string): value is Permission {
  return (PERMISSIONS as readonly string[]).includes(value);
}

/** Icon keys, mapped to lucide components on the client (component functions cannot cross to the client). */
export type AdminIcon = "dashboard" | "products" | "categories" | "orders" | "users" | "roles" | "payments" | "notifications" | "baskets" | "audit" | "system";

export interface AdminSection {
  label: string;
  href: string;
  icon: AdminIcon;
  /** The permission that shows the section; null means any admin permission. */
  permission: Permission | null;
}

/** Every admin section, in sidebar order. A section is added here in the stage that builds its page. */
export const ADMIN_SECTIONS: readonly AdminSection[] = [
  { label: "Dashboard", href: "/adminPanel", icon: "dashboard", permission: null },
  { label: "Products", href: "/adminPanel/products", icon: "products", permission: "catalog.read" },
  { label: "Categories", href: "/adminPanel/categories", icon: "categories", permission: "catalog.read" },
  { label: "Orders", href: "/adminPanel/orders", icon: "orders", permission: "orders.read" },
  { label: "Payments", href: "/adminPanel/payments", icon: "payments", permission: "payments.read" },
  { label: "Baskets", href: "/adminPanel/baskets", icon: "baskets", permission: "baskets.read" },
  { label: "Notifications", href: "/adminPanel/notifications", icon: "notifications", permission: "notifications.read" },
  { label: "Users", href: "/adminPanel/users", icon: "users", permission: "users.read" },
  { label: "Roles", href: "/adminPanel/roles", icon: "roles", permission: "users.read" },
  { label: "Audit trail", href: "/adminPanel/audit", icon: "audit", permission: "audit.read" },
  { label: "System", href: "/adminPanel/system", icon: "system", permission: "system.manage" },
];

export function canSee(permissions: readonly Permission[], section: AdminSection): boolean {
  return section.permission === null ? permissions.length > 0 : permissions.includes(section.permission);
}

export function visibleSections(permissions: readonly Permission[]): AdminSection[] {
  return ADMIN_SECTIONS.filter((section) => canSee(permissions, section));
}

/**
 * Shown when a service answers a bare 403 to a caller whose profile holds the permission. The profile is read from
 * Identity on every page, while the services go by the access token, which keeps the rights it was issued with for up
 * to 15 minutes (conventions §5).
 */
export const RECENT_CHANGE_HINT =
  "If your access was changed a moment ago, sign out and in again, or wait up to 15 minutes for it to take effect.";
