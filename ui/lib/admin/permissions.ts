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

/**
 * The read permission each acting one is useless without. Identity refuses to save a role that has the first without the
 * second (400 on `permissions`), so the role editor ticks both. A copy of EShopPermissions.RequiredRead.
 */
export const REQUIRED_READ: Partial<Record<Permission, Permission>> = {
  "catalog.write": "catalog.read",
  "orders.write": "orders.read",
  "payments.write": "payments.read",
  "payments.refund": "payments.read",
  "users.manage": "users.read",
  "roles.manage": "users.read",
  "notifications.manage": "notifications.read",
};

/** The vocabulary as the role editor shows it: by area, with what each permission lets someone do (conventions §5). */
export const PERMISSION_GROUPS: readonly { area: string; items: readonly { permission: Permission; grants: string }[] }[] = [
  {
    area: "Catalog",
    items: [
      { permission: "catalog.read", grants: "See drafts, deleted products and stock reports" },
      { permission: "catalog.write", grants: "Create, change, publish and delete products and categories" },
    ],
  },
  {
    area: "Orders",
    items: [
      { permission: "orders.read", grants: "See every order, its notes and history" },
      { permission: "orders.write", grants: "Ship, deliver, cancel and edit orders, add notes" },
    ],
  },
  {
    area: "Payments",
    items: [
      { permission: "payments.read", grants: "See and export every payment" },
      { permission: "payments.write", grants: "Record and settle payments, replay failed webhooks" },
      { permission: "payments.refund", grants: "Refund a payment" },
    ],
  },
  {
    area: "Users and roles",
    items: [
      { permission: "users.read", grants: "See accounts, their sessions, and the roles" },
      { permission: "users.manage", grants: "Create, edit, lock and delete accounts" },
      { permission: "roles.manage", grants: "Create, edit and delete roles, and choose who has them" },
    ],
  },
  {
    area: "Notifications",
    items: [
      { permission: "notifications.read", grants: "See the emails that were sent" },
      { permission: "notifications.manage", grants: "Resend, retry and close them, send test emails" },
    ],
  },
  {
    area: "Everything else",
    items: [
      { permission: "baskets.read", grants: "See the baskets of other users" },
      { permission: "audit.read", grants: "Read the audit trail" },
      { permission: "system.manage", grants: "Health, settings, cache, and messages that failed to send" },
    ],
  },
];

/**
 * Whether someone who holds `held` may put `permission` into a role. Identity refuses what they do not hold themselves
 * (403), and a permission whose read they lack could only be saved together with that read.
 */
export function canGrant(held: readonly Permission[], permission: Permission): boolean {
  const read = REQUIRED_READ[permission];
  return held.includes(permission) && (read === undefined || held.includes(read));
}

/** The set after ticking or clearing one box: a write brings its read along, and a read takes its writes with it. */
export function withPermission(set: readonly Permission[], permission: Permission, ticked: boolean): Permission[] {
  const read = REQUIRED_READ[permission];
  return PERMISSIONS.filter((other) => {
    if (other === permission) return ticked;
    if (ticked && other === read) return true;
    if (!ticked && REQUIRED_READ[other] === permission) return false;
    return set.includes(other);
  });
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
