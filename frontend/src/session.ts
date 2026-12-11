// Oturum bilgisinin tarayıcıda saklanması.
import type { Session } from './types';
import { z } from 'zod';

const sessionSchema = z.object({
  accessToken: z.string().min(1), expiresAt: z.string().refine(value => Date.parse(value) > Date.now()),
  user: z.object({ id: z.string().min(1), name: z.string().min(1), email: z.string().email(), role: z.enum(['Admin', 'Manager', 'Viewer']), isActive: z.boolean(), createdAt: z.string(), updatedAt: z.string().nullable() }),
});

const key = 'catalog.session';
let current: Session | null = read();
const listeners = new Set<() => void>();

// "Beni hatırla" seçilen oturum localStorage'da (tarayıcı kapanınca da kalır), diğerleri sessionStorage'da tutulur.
function read(): Session | null {
  for (const storage of [sessionStorage, localStorage]) {
    try {
      const parsed = sessionSchema.safeParse(JSON.parse(storage.getItem(key) ?? 'null'));
      if (parsed.success) return parsed.data;
      storage.removeItem(key);
    } catch { /* Invalid or unavailable storage starts an unauthenticated session. */ }
  }
  return null;
}

export const sessionStore = {
  get: () => current,
  subscribe: (callback: () => void) => { listeners.add(callback); return () => { listeners.delete(callback); }; },
  set: (session: Session | null, remember?: boolean) => {
    current = session;
    try {
      // Önceki oturumun yeri korunur (ör. hatırlanan oturum 401 sonrası silinirken); yeni girişte seçime göre yazılır.
      const keep = remember ?? localStorage.getItem(key) !== null;
      sessionStorage.removeItem(key);
      localStorage.removeItem(key);
      if (session) (keep ? localStorage : sessionStorage).setItem(key, JSON.stringify(session));
    } catch { /* Keep the in-memory session usable when browser storage is unavailable. */ }
    listeners.forEach(callback => callback());
  },
};
