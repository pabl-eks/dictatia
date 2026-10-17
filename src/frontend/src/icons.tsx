import { KeyRound, LogOut, Mail, Network, Plug, UserCog, Users } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'

export const navigationIcons = {
  users: Users,
  network: Network,
  'user-cog': UserCog,
  mail: Mail,
  plug: Plug,
  'key-round': KeyRound,
  'log-out': LogOut,
} satisfies Record<string, LucideIcon>

export type NavigationIconName = keyof typeof navigationIcons

export function NavigationIcon({ name }: { name: NavigationIconName }) {
  const Icon = navigationIcons[name]
  return <Icon className="nav-icon" data-nav-icon={name} size={20} strokeWidth={1.75} aria-hidden="true" focusable="false" />
}
