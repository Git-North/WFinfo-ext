/**
 * Sort order for paths: by UTF-16 code units, like a plain sort() of strings.
 * Why not localeCompare: its order can depend on the machine's language
 * setting, and these lists must be the same everywhere.
 * [Claude Opus 5.5, 2026-11-30]
 */
export function byText(a: string, b: string): number {
  if (a < b) return -1;
  return a > b ? 1 : 0;
}
