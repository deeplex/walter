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
import { validateUmlage, validateUmlageVersion } from '$walter/lib';
import type { WalterUmlageEntry } from '$walter/lib';
import { createRouteFetch } from '../../test-helpers/route-fetch';
import WalterUmlage from './WalterUmlage.svelte';

const fetchImpl = createRouteFetch({
    '/api/selection/umlageschluessel': [
        { id: 0, text: 'n. WF' },
        { id: 4, text: 'n. NF' }
    ],
    '/api/selection/umlagetypen': [{ id: 7, text: 'Grundsteuer' }],
    '/api/selection/hkvo_p9a2': [
        { id: 0, text: 'Satz 1' },
        { id: 1, text: 'Satz 2' },
        { id: 2, text: 'Satz 4' }
    ]
});

// Carbon verknüpft Label und Eingabefeld nur über `for`.
async function feld(container: HTMLElement, label: string) {
    return waitFor(() => {
        const element = [...container.querySelectorAll('label')].find(
            (l) => l.textContent?.trim() === label
        );
        const input = element && document.getElementById(element.htmlFor);
        if (!input) throw new Error(`Kein Feld "${label}"`);
        return input as HTMLInputElement;
    });
}

async function waehle(
    ansicht: {
        container: HTMLElement;
        getByText: (text: string) => HTMLElement;
    },
    label: string,
    option: string
) {
    await fireEvent.click(await feld(ansicht.container, label));
    await fireEvent.click(await waitFor(() => ansicht.getByText(option)));
}

describe('WalterUmlage: neue Umlage', () => {
    afterEach(cleanup);

    it.each([
        [0, 'n. WF'],
        [4, 'n. NF']
    ])('übernimmt Schlüssel %i und Beginn in den Eintrag', async (id, text) => {
        const entry: Partial<WalterUmlageEntry> = {};
        const ansicht = render(WalterUmlage, {
            props: { entry, fetchImpl }
        });

        await waehle(ansicht, 'Umlageschlüssel', text);
        await fireEvent.input(await feld(ansicht.container, 'Beginn'), {
            target: { value: '01.02.2026' }
        });
        // Eine spätere Auswahl darf die früheren Eingaben nicht verwerfen.
        await waehle(ansicht, 'Betriebskostentyp der Umlage', 'Grundsteuer');

        expect((await feld(ansicht.container, 'Umlageschlüssel')).value).toBe(
            text
        );
        expect((await feld(ansicht.container, 'Beginn')).value).toBe(
            '01.02.2026'
        );
        expect(entry.schluessel?.id).toBe(id);
        expect(entry.versionen).toHaveLength(1);
        expect(entry.versionen?.[0].schluessel.id).toBe(id);
        expect(entry.versionen?.[0].beginn).toBe('2026-02-01');
        expect(validateUmlage(entry)).toBe(true);
    });
});

describe('Validierung des Umlageschlüssels', () => {
    const typ = { id: 7 };
    const schluessel = { id: 0 };

    it('verlangt bei einer neuen Umlage den Beginn', () => {
        expect(validateUmlage({ typ, schluessel, versionen: [{}] })).toBe(
            false
        );
    });

    it('verlangt bei einer bestehenden Umlage keinen Beginn', () => {
        expect(validateUmlage({ id: 1, typ, schluessel })).toBe(true);
    });

    it('lehnt einen fehlenden Schlüssel ab', () => {
        expect(validateUmlage({ id: 1, typ })).toBe(false);
        expect(validateUmlageVersion({ beginn: '2026-01-01' })).toBe(false);
    });

    it('akzeptiert in der Version den Schlüssel mit der Id 0', () => {
        expect(
            validateUmlageVersion({ beginn: '2026-01-01', schluessel })
        ).toBe(true);
    });
});
