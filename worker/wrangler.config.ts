import { defineWranglerConfig } from "wrangler/experimental-config";

export default defineWranglerConfig({
	// Built by tools/make-catalog.sh. Captures are too big for a deployment and go to R2.
	assetsDirectory: "../build/release/site",
});
