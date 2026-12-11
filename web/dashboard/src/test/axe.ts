import axe from 'axe-core';

/** Runs axe on a rendered container and returns readable violations (empty when accessible). */
export async function axeViolations(container: Element): Promise<string[]> {
  // Colour contrast needs real layout and CSS, which jsdom does not have; contrast is checked in the browser pass.
  const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } });
  return result.violations.map((v) => `${v.id}: ${v.help} (${v.nodes.map((n) => n.target.join(' ')).join(', ')})`);
}
