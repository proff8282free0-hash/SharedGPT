CREATE TABLE `classic_links` (
	`user_id` text PRIMARY KEY NOT NULL,
	`name` text NOT NULL,
	`code_hash` text,
	`code_until` integer,
	`token_hash` text,
	`token_until` integer
);
--> statement-breakpoint
CREATE UNIQUE INDEX `classic_links_code_hash_unique` ON `classic_links` (`code_hash`);--> statement-breakpoint
CREATE UNIQUE INDEX `classic_links_token_hash_unique` ON `classic_links` (`token_hash`);