/** @type {import('tailwindcss').Config} */
module.exports = {
  content: ["./Components/**/*.{razor,html,cs}", "./wwwroot/**/*.html"],
  theme: {
    // No rounded corners anywhere: every radius utility resolves to 0.
    borderRadius: {
      none: "0",
      DEFAULT: "0",
      sm: "0", md: "0", lg: "0", xl: "0", "2xl": "0", "3xl": "0", full: "0",
    },
    extend: {
      fontFamily: {
        mono: ['ui-monospace', 'SFMono-Regular', 'Menlo', 'Consolas', 'monospace'],
      },
    },
  },
  plugins: [],
};
