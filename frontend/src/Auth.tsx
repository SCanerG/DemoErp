// Oturum bilgisini uygulamaya sağlar.
import { createContext, useContext, useEffect, useState, useSyncExternalStore, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { sessionStore } from './session';
import type { Session } from './types';

const AuthContext = createContext<{ session: Session | null; login: (value: Session, remember?: boolean) => void; logout: () => void } | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const session = useSyncExternalStore(sessionStore.subscribe, sessionStore.get);
  const queryClient = useQueryClient();
  useEffect(() => { if (!session) queryClient.clear(); }, [session, queryClient]);
  // Hatırlanan oturum 30 gün sürer; setTimeout en fazla ~24 gün bekleyebildiği için günde bir yeniden bakılır.
  const [check, setCheck] = useState(0);
  useEffect(() => {
    if (!session) return;
    const delay = Date.parse(session.expiresAt) - Date.now();
    if (delay <= 0) { sessionStore.set(null); return; }
    const timer = window.setTimeout(() => setCheck(value => value + 1), Math.min(delay, 86_400_000));
    return () => window.clearTimeout(timer);
  }, [session, check]);
  return <AuthContext.Provider value={{ session,
    login: (value, remember) => { queryClient.clear(); sessionStore.set(value, remember ?? false); },
    logout: () => { sessionStore.set(null); queryClient.clear(); } }}>
    {children}
  </AuthContext.Provider>;
}

export function useAuth() {
  const auth = useContext(AuthContext);
  if (!auth) throw new Error('AuthProvider is required.');
  return auth;
}
