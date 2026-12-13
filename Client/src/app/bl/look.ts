// A bot looks like its name: the animal of its name, in the colour of its name. The server keeps it on
// the seat ("look": "<animal>|<hex>", Services/RandomNamesUtil.Look); the kit draws it (.ui-av.animal).
export interface BotLook { pic: string; c: string; }

export function botLook(p?: {attributes?: any}): BotLook | null {
  const w = String(p?.attributes?.['look'] || '').split('|');
  return w.length === 2 ? {pic: `url(/heads/animals/${w[0]}.face.webp)`, c: w[1]} : null;
}
