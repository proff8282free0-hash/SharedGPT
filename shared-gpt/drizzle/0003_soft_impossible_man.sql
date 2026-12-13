ALTER TABLE `messages` ADD `object_id` text;--> statement-breakpoint
CREATE INDEX `message_objects` ON `messages` (`object_id`);--> statement-breakpoint
ALTER TABLE `rooms` ADD `vault_owner` text;--> statement-breakpoint
CREATE UNIQUE INDEX `rooms_vault_owner_unique` ON `rooms` (`vault_owner`);--> statement-breakpoint
ALTER TABLE `uploads` ADD `source` text DEFAULT 'chat' NOT NULL;