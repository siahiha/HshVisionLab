import { useEffect, useState } from "react";

type Theme = "dark" | "light";
const storageKey = "hsh-vision-theme";

export function useTheme() {
  const [theme, setTheme] = useState<Theme>(() =>
    document.documentElement.dataset.theme === "light" ? "light" : "dark",
  );

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    document.querySelector('meta[name="theme-color"]')?.setAttribute(
      "content", theme === "light" ? "#f3f6fa" : "#111214",
    );
    try {
      localStorage.setItem(storageKey, theme);
    } catch { /* Theme switching also works when storage is unavailable. */ }
  }, [theme]);

  return {
    theme,
    toggleTheme: () => setTheme(current => current === "dark" ? "light" : "dark"),
  };
}
