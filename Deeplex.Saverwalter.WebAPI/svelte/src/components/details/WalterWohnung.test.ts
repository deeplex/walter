// Copyright (c) 2023-2026 Kai Lawrence
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
//
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, fireEvent, render, waitFor } from '@testing-library/svelte';
import { validateWohnung } from '$walter/lib';
import type { WalterWohnungEntry } from '$walter/lib';
import WalterWohnung from './WalterWohnung.svelte';

// Carbon verknüpft Label und Eingabefeld nur über `for`.
async function gib(container: HTMLElement, label: string, value: string) {
    const input = await waitFor(() => {
        const element = [...container.querySelectorAll('label')].find(
            (l) => l.textContent?.trim() === label
        );
        const feld = element && document.getElementById(element.htmlFor);
        if (!feld) throw new Error(`Kein Feld "${label}"`);
        return feld as HTMLInputElement;
    });
    await fireEvent.input(input, { target: { value } });
    // Text- und Zahlenfelder übernehmen erst beim Verlassen (`change`).
    await fireEvent.change(input, { target: { value } });
}

describe('WalterWohnung: neue Wohnung', () => {
    afterEach(cleanup);

    it('übernimmt Bezeichnung, Beginn und Maße in den Eintrag', async () => {
        const entry: Partial<WalterWohnungEntry> = {};
        const { container } = render(WalterWohnung, { props: { entry } });

        await gib(container, 'Straße', 'Musterweg');
        await gib(container, 'Hausnr.', '1');
        await gib(container, 'Postleitzahl', '12345');
        await gib(container, 'Stadt', 'Musterstadt');
        await gib(container, 'Bezeichnung', 'EG links');
        await gib(container, 'Beginn', '01.02.2026');
        await gib(container, 'Wohnfläche', '60');
        await gib(container, 'Nutzfläche', '70');
        await gib(container, 'Miteigentumsanteile', '100');
        await gib(container, 'Einheiten', '1');

        await waitFor(() => expect(validateWohnung(entry)).toBe(true));
        expect(entry.versionen?.[0].beginn).toBe('2026-02-01');
        expect(entry.adresse?.strasse).toBe('Musterweg');
        expect(entry.bezeichnung).toBe('EG links');
        expect(entry.wohnflaeche).toBe(60);
        expect(entry.nutzflaeche).toBe(70);
        expect(entry.miteigentumsanteile).toBe(100);
        expect(entry.einheiten).toBe(1);
    });
});
