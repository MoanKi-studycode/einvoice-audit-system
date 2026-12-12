export function normalizeSearchText(value: string | null | undefined): string {
  return (value ?? '')
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/đ/g, 'd')
    .replace(/Đ/g, 'D')
    .toLowerCase()
    .trim();
}

export function matchesSearch(query: string, ...fields: Array<string | number | null | undefined>): boolean {
  const needle = normalizeSearchText(query);
  if (!needle) {
    return true;
  }
  return fields.some(
    (field) => field !== null && field !== undefined && normalizeSearchText(String(field)).includes(needle),
  );
}

export function matchesOption<T>(selected: T | undefined, value: T): boolean {
  return selected === undefined || selected === value;
}
