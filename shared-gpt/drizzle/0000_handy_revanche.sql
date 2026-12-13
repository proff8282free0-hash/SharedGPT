CREATE TABLE `device_codes` (
	`user_id` text PRIMARY KEY NOT NULL,
	`name` text NOT NULL,
	`code_hash` text NOT NULL,
	`expires_at` integer NOT NULL
);
--> statement-breakpoint
CREATE UNIQUE INDEX `device_codes_code_hash_unique` ON `device_codes` (`code_hash`);--> statement-breakpoint
CREATE INDEX `codes_expiry` ON `device_codes` (`expires_at`);--> statement-breakpoint
CREATE TABLE `members` (
	`room_id` text NOT NULL,
	`user_id` text NOT NULL,
	`name` text NOT NULL,
	`joined_at` integer NOT NULL,
	PRIMARY KEY(`room_id`, `user_id`),
	FOREIGN KEY (`room_id`) REFERENCES `rooms`(`id`) ON UPDATE no action ON DELETE no action
);
--> statement-breakpoint
CREATE INDEX `member_rooms` ON `members` (`user_id`,`joined_at`);--> statement-breakpoint
CREATE TABLE `messages` (
	`seq` integer PRIMARY KEY AUTOINCREMENT NOT NULL,
	`id` text NOT NULL,
	`room_id` text NOT NULL,
	`sender_id` text NOT NULL,
	`recipient_id` text,
	`text` text NOT NULL,
	`created_at` integer NOT NULL,
	`source` text NOT NULL,
	`request_id` text NOT NULL,
	`signature` text NOT NULL,
	`file_id` text,
	`file_name` text,
	`file_size` integer,
	FOREIGN KEY (`room_id`) REFERENCES `rooms`(`id`) ON UPDATE no action ON DELETE no action
);
--> statement-breakpoint
CREATE UNIQUE INDEX `messages_id_unique` ON `messages` (`id`);--> statement-breakpoint
CREATE UNIQUE INDEX `messages_file_id_unique` ON `messages` (`file_id`);--> statement-breakpoint
CREATE INDEX `room_history` ON `messages` (`room_id`,`seq`);--> statement-breakpoint
CREATE UNIQUE INDEX `sender_request` ON `messages` (`sender_id`,`request_id`);--> statement-breakpoint
CREATE TABLE `rooms` (
	`id` text PRIMARY KEY NOT NULL,
	`name` text NOT NULL,
	`owner_id` text NOT NULL,
	`created_at` integer NOT NULL,
	`invite_hash` text,
	`invite_until` integer
);
--> statement-breakpoint
CREATE UNIQUE INDEX `rooms_invite_hash_unique` ON `rooms` (`invite_hash`);--> statement-breakpoint
CREATE TABLE `device_sessions` (
	`token_hash` text PRIMARY KEY NOT NULL,
	`user_id` text NOT NULL,
	`name` text NOT NULL,
	`expires_at` integer NOT NULL
);
--> statement-breakpoint
CREATE INDEX `sessions_expiry` ON `device_sessions` (`expires_at`);