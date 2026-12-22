import { bindings, defineConfig } from "cf/config";

export default defineConfig({
	worker: {
		name: "vdgs",
		compatibilityDate: "2026-08-01",
		entrypoint: "src/index.ts",
		observability: {
			enabled: true,
		},
		domains: [
			"vdgs.saqoo.sh",
		],
		env: {
			CAPTURES: bindings.r2({
				name: "vdgs",
			}),
			ASSETS: bindings.assets(),
		},
	},
});
