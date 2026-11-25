import { CalendarClock, CalendarDays, ClipboardCheck, Database, FileText, House, KeyRound, LogOut, Mail, MapPin, MessageCircle, Network, Phone, Plug, UserCog, Users, Video } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'

export const navigationIcons = {
  home: House,
  users: Users,
  network: Network,
  'user-cog': UserCog,
  mail: Mail,
  plug: Plug,
  database: Database,
  'calendar-clock': CalendarClock,
  'calendar-days': CalendarDays,
  'map-pin': MapPin,
  'clipboard-check': ClipboardCheck,
  'file-text': FileText,
  'key-round': KeyRound,
  'log-out': LogOut,
} satisfies Record<string, LucideIcon>

export type NavigationIconName = keyof typeof navigationIcons

export function NavigationIcon({ name }: { name: NavigationIconName }) {
  const Icon = navigationIcons[name]
  return <Icon className="nav-icon" data-nav-icon={name} size={20} strokeWidth={1.75} aria-hidden="true" focusable="false" />
}

export const activityIcons = {
  VISIT: Users,
  CALL: Phone,
  EMAIL: Mail,
  MEETING: Video,
  MESSAGE: MessageCircle,
} satisfies Record<string, LucideIcon>

export type ActivityIconName = keyof typeof activityIcons

export function ActivityIcon({ name }: { name: ActivityIconName }) {
  const Icon = activityIcons[name]
  return <Icon className="activity-icon" data-activity-icon={name} size={20} strokeWidth={1.75} aria-hidden="true" focusable="false" />
}
