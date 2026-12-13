CREATE TABLE `upload_parts` (
	`upload_id` text NOT NULL,
	`part` integer NOT NULL,
	`digest` text NOT NULL,
	`etag` text NOT NULL,
	PRIMARY KEY(`upload_id`, `part`),
	FOREIGN KEY (`upload_id`) REFERENCES `uploads`(`id`) ON UPDATE no action ON DELETE cascade
);
--> statement-breakpoint
CREATE TABLE `uploads` (
	`id` text PRIMARY KEY NOT NULL,
	`owner` text NOT NULL,
	`room_id` text NOT NULL,
	`recipient` text,
	`text` text NOT NULL,
	`request_id` text NOT NULL,
	`signature` text NOT NULL,
	`name` text NOT NULL,
	`size` integer NOT NULL,
	`file_id` text NOT NULL,
	`handle` text NOT NULL,
	`expires` integer NOT NULL,
	`lease` text,
	`lease_until` integer DEFAULT 0 NOT NULL,
	FOREIGN KEY (`room_id`) REFERENCES `rooms`(`id`) ON UPDATE no action ON DELETE no action
);
--> statement-breakpoint
CREATE UNIQUE INDEX `uploads_file_id_unique` ON `uploads` (`file_id`);--> statement-breakpoint
CREATE UNIQUE INDEX `owner_request` ON `uploads` (`owner`,`request_id`);--> statement-breakpoint
CREATE INDEX `uploads_expiry` ON `uploads` (`expires`);--> statement-breakpoint
ALTER TABLE `messages` ADD `upload_id` text;--> statement-breakpoint
CREATE UNIQUE INDEX `messages_upload_id_unique` ON `messages` (`upload_id`);