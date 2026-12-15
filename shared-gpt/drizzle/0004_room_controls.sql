CREATE TABLE `discarded_files` (
	`object_id` text PRIMARY KEY NOT NULL,
	`handle` text,
	`retry_at` integer NOT NULL
);
--> statement-breakpoint
CREATE INDEX `discarded_retry` ON `discarded_files` (`retry_at`);--> statement-breakpoint
ALTER TABLE `rooms` ADD `settings_version` integer DEFAULT 0 NOT NULL;--> statement-breakpoint
ALTER TABLE `rooms` ADD `settings` text DEFAULT '{}' NOT NULL;--> statement-breakpoint
CREATE INDEX `uploads_room` ON `uploads` (`room_id`);