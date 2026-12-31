using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Timetabling.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "clash_groups",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    program = table.Column<int>(type: "integer", nullable: false),
                    plan = table.Column<int>(type: "integer", nullable: false),
                    year_level = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_clash_groups", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "constraint_templates",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_constraint_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "course_groups",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    label = table.Column<string>(type: "text", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    pearson = table.Column<int>(type: "integer", nullable: false),
                    section_limit = table.Column<int>(type: "integer", nullable: false),
                    needs_computers = table.Column<bool>(type: "boolean", nullable: false),
                    is_online = table.Column<bool>(type: "boolean", nullable: false),
                    meeting_slots = table.Column<int>(type: "integer", nullable: false),
                    is_timetabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_course_groups", x => x.id);
                    table.CheckConstraint("ck_course_group_meeting_slots", "meeting_slots IN (1, 2)");
                    table.CheckConstraint("ck_course_group_section_limit", "section_limit > 0");
                });

            migrationBuilder.CreateTable(
                name: "day_patterns",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "text", nullable: false),
                    days = table.Column<int>(type: "integer", nullable: false),
                    for_fall_spring = table.Column<bool>(type: "boolean", nullable: false),
                    for_summer = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_day_patterns", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "halls",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "text", nullable: false),
                    capacity = table.Column<int>(type: "integer", nullable: false),
                    has_computers = table.Column<bool>(type: "boolean", nullable: false),
                    equipment = table.Column<string>(type: "text", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_halls", x => x.id);
                    table.CheckConstraint("ck_hall_capacity", "capacity > 0");
                });

            migrationBuilder.CreateTable(
                name: "instructors",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    rank = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    available_in_summer = table.Column<bool>(type: "boolean", nullable: false),
                    max_sections_override = table.Column<int>(type: "integer", nullable: true),
                    max_subjects_override = table.Column<int>(type: "integer", nullable: true),
                    min_sections_override = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_instructors", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "rank_limits",
                columns: table => new
                {
                    rank = table.Column<int>(type: "integer", nullable: false),
                    max_sections = table.Column<int>(type: "integer", nullable: false),
                    max_subjects = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rank_limits", x => x.rank);
                });

            migrationBuilder.CreateTable(
                name: "terms",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "text", nullable: false),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    academic_year_start = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terms", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "time_slots",
                columns: table => new
                {
                    index = table.Column<int>(type: "integer", nullable: false),
                    start = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    end = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    is_overflow = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_time_slots", x => x.index);
                    table.CheckConstraint("ck_time_slot_index", "index BETWEEN 1 AND 6");
                });

            migrationBuilder.CreateTable(
                name: "rule_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    template_id = table.Column<int>(type: "integer", nullable: false),
                    rule_id = table.Column<string>(type: "text", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    weight = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rule_settings", x => x.id);
                    table.ForeignKey(
                        name: "fk_rule_settings_constraint_templates_template_id",
                        column: x => x.template_id,
                        principalTable: "constraint_templates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "clash_group_course",
                columns: table => new
                {
                    clash_group_id = table.Column<int>(type: "integer", nullable: false),
                    courses_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_clash_group_course", x => new { x.clash_group_id, x.courses_id });
                    table.ForeignKey(
                        name: "fk_clash_group_course_clash_groups_clash_group_id",
                        column: x => x.clash_group_id,
                        principalTable: "clash_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_clash_group_course_course_groups_courses_id",
                        column: x => x.courses_id,
                        principalTable: "course_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "course_codes",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "text", nullable: false),
                    course_group_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_course_codes", x => x.id);
                    table.ForeignKey(
                        name: "fk_course_codes_course_groups_course_group_id",
                        column: x => x.course_group_id,
                        principalTable: "course_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plan_courses",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    plan = table.Column<int>(type: "integer", nullable: false),
                    program = table.Column<int>(type: "integer", nullable: false),
                    year_level = table.Column<int>(type: "integer", nullable: false),
                    semester = table.Column<string>(type: "text", nullable: false),
                    is_elective = table.Column<bool>(type: "boolean", nullable: false),
                    course_group_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plan_courses", x => x.id);
                    table.ForeignKey(
                        name: "fk_plan_courses_course_groups_course_group_id",
                        column: x => x.course_group_id,
                        principalTable: "course_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "course_group_fixed_hall",
                columns: table => new
                {
                    course_group_id = table.Column<int>(type: "integer", nullable: false),
                    fixed_halls_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_course_group_fixed_hall", x => new { x.course_group_id, x.fixed_halls_id });
                    table.ForeignKey(
                        name: "fk_course_group_fixed_hall_course_groups_course_group_id",
                        column: x => x.course_group_id,
                        principalTable: "course_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_course_group_fixed_hall_halls_fixed_halls_id",
                        column: x => x.fixed_halls_id,
                        principalTable: "halls",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hall_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    hall_id = table.Column<int>(type: "integer", nullable: false),
                    alias = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hall_aliases", x => x.id);
                    table.ForeignKey(
                        name: "fk_hall_aliases_halls_hall_id",
                        column: x => x.hall_id,
                        principalTable: "halls",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "instructor_aliases",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    instructor_id = table.Column<int>(type: "integer", nullable: false),
                    alias = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_instructor_aliases", x => x.id);
                    table.ForeignKey(
                        name: "fk_instructor_aliases_instructors_instructor_id",
                        column: x => x.instructor_id,
                        principalTable: "instructors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "eligibilities",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    instructor_id = table.Column<int>(type: "integer", nullable: false),
                    course_group_id = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<int>(type: "integer", nullable: false),
                    term_id = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_eligibilities", x => x.id);
                    table.ForeignKey(
                        name: "fk_eligibilities_course_groups_course_group_id",
                        column: x => x.course_group_id,
                        principalTable: "course_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_eligibilities_instructors_instructor_id",
                        column: x => x.instructor_id,
                        principalTable: "instructors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_eligibilities_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "instructor_preferences",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    instructor_id = table.Column<int>(type: "integer", nullable: false),
                    term_id = table.Column<int>(type: "integer", nullable: false),
                    preferred_slots = table.Column<List<int>>(type: "integer[]", nullable: false),
                    ok_with_saturday = table.Column<bool>(type: "boolean", nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    provenance_source_file = table.Column<string>(type: "text", nullable: true),
                    provenance_source_sheet = table.Column<string>(type: "text", nullable: true),
                    provenance_source_cell = table.Column<string>(type: "text", nullable: true),
                    provenance_imported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_instructor_preferences", x => x.id);
                    table.ForeignKey(
                        name: "fk_instructor_preferences_instructors_instructor_id",
                        column: x => x.instructor_id,
                        principalTable: "instructors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_instructor_preferences_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "instructor_unavailabilities",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    instructor_id = table.Column<int>(type: "integer", nullable: false),
                    term_id = table.Column<int>(type: "integer", nullable: false),
                    day = table.Column<int>(type: "integer", nullable: false),
                    slot_index = table.Column<int>(type: "integer", nullable: false),
                    approved = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_instructor_unavailabilities", x => x.id);
                    table.ForeignKey(
                        name: "fk_instructor_unavailabilities_instructors_instructor_id",
                        column: x => x.instructor_id,
                        principalTable: "instructors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_instructor_unavailabilities_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "offerings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    term_id = table.Column<int>(type: "integer", nullable: false),
                    course_group_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_offerings", x => x.id);
                    table.ForeignKey(
                        name: "fk_offerings_course_groups_course_group_id",
                        column: x => x.course_group_id,
                        principalTable: "course_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_offerings_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "timetable_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    origin = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_timetable_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_timetable_versions_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sections",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    offering_id = table.Column<int>(type: "integer", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    planning_size = table.Column<int>(type: "integer", nullable: true),
                    capacity_override = table.Column<int>(type: "integer", nullable: false),
                    provenance_source_file = table.Column<string>(type: "text", nullable: true),
                    provenance_source_sheet = table.Column<string>(type: "text", nullable: true),
                    provenance_source_cell = table.Column<string>(type: "text", nullable: true),
                    provenance_imported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sections", x => x.id);
                    table.CheckConstraint("ck_section_capacity_override", "capacity_override BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "fk_sections_offerings_offering_id",
                        column: x => x.offering_id,
                        principalTable: "offerings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "assignments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    section_id = table.Column<int>(type: "integer", nullable: false),
                    day_pattern_id = table.Column<int>(type: "integer", nullable: false),
                    start_slot = table.Column<int>(type: "integer", nullable: false),
                    hall_id = table.Column<int>(type: "integer", nullable: true),
                    instructor_id = table.Column<int>(type: "integer", nullable: true),
                    lock_time = table.Column<bool>(type: "boolean", nullable: false),
                    lock_hall = table.Column<bool>(type: "boolean", nullable: false),
                    lock_instructor = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assignments", x => x.id);
                    table.CheckConstraint("ck_assignment_start_slot", "start_slot BETWEEN 1 AND 6");
                    table.ForeignKey(
                        name: "fk_assignments_day_patterns_day_pattern_id",
                        column: x => x.day_pattern_id,
                        principalTable: "day_patterns",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_assignments_halls_hall_id",
                        column: x => x.hall_id,
                        principalTable: "halls",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_assignments_instructors_instructor_id",
                        column: x => x.instructor_id,
                        principalTable: "instructors",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_assignments_sections_section_id",
                        column: x => x.section_id,
                        principalTable: "sections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_assignments_timetable_versions_version_id",
                        column: x => x.version_id,
                        principalTable: "timetable_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "constraint_templates",
                columns: new[] { "id", "is_default", "name" },
                values: new object[] { 1, true, "Default (D-26)" });

            migrationBuilder.InsertData(
                table: "day_patterns",
                columns: new[] { "id", "code", "days", "for_fall_spring", "for_summer" },
                values: new object[,]
                {
                    { 1, "SUN/WED", 18, true, false },
                    { 2, "MON/THU", 36, true, false },
                    { 3, "SAT/TUE", 9, true, false },
                    { 4, "SUN/MON/TUE/WED", 30, false, true },
                    { 5, "MON/WED", 20, false, true },
                    { 6, "THU/SAT", 33, false, true }
                });

            migrationBuilder.InsertData(
                table: "halls",
                columns: new[] { "id", "capacity", "code", "equipment", "has_computers", "is_active" },
                values: new object[,]
                {
                    { 1, 27, "S-207", null, false, true },
                    { 2, 28, "S-208", null, true, true },
                    { 3, 30, "S-209", null, false, true },
                    { 4, 30, "S-210", null, true, true },
                    { 5, 30, "S-212", "IoT", true, true },
                    { 6, 30, "S-214", "IoT", true, true },
                    { 7, 30, "W07", null, true, true },
                    { 8, 30, "W10", null, true, true },
                    { 9, 35, "IJC-01", null, true, true },
                    { 10, 35, "IJC-02", null, true, true },
                    { 11, 30, "IJC-06", null, false, true },
                    { 12, 30, "N-001", null, false, true }
                });

            migrationBuilder.InsertData(
                table: "rank_limits",
                columns: new[] { "rank", "max_sections", "max_subjects" },
                values: new object[,]
                {
                    { 1, 3, 2 },
                    { 2, 4, 2 },
                    { 3, 4, 2 },
                    { 4, 3, 3 },
                    { 5, 5, 3 },
                    { 6, 5, 3 },
                    { 7, 5, 3 }
                });

            migrationBuilder.InsertData(
                table: "time_slots",
                columns: new[] { "index", "end", "is_overflow", "start" },
                values: new object[,]
                {
                    { 1, new TimeOnly(10, 0, 0), false, new TimeOnly(8, 30, 0) },
                    { 2, new TimeOnly(11, 30, 0), false, new TimeOnly(10, 0, 0) },
                    { 3, new TimeOnly(13, 0, 0), false, new TimeOnly(11, 30, 0) },
                    { 4, new TimeOnly(14, 30, 0), false, new TimeOnly(13, 0, 0) },
                    { 5, new TimeOnly(16, 0, 0), false, new TimeOnly(14, 30, 0) },
                    { 6, new TimeOnly(17, 30, 0), true, new TimeOnly(16, 0, 0) }
                });

            migrationBuilder.InsertData(
                table: "hall_aliases",
                columns: new[] { "id", "alias", "hall_id" },
                values: new object[,]
                {
                    { 1, "S207", 1 },
                    { 2, "S208", 2 },
                    { 3, "S210", 4 },
                    { 4, "S212", 5 },
                    { 5, "S-212 TUS", 5 },
                    { 6, "S214", 6 },
                    { 7, "W-B07", 7 },
                    { 8, "W-B10", 8 },
                    { 9, "Iman1", 9 },
                    { 10, "Iman 7", 9 },
                    { 11, "Iman2", 10 },
                    { 12, "Iman 8", 10 }
                });

            migrationBuilder.InsertData(
                table: "rule_settings",
                columns: new[] { "id", "enabled", "rule_id", "template_id", "weight" },
                values: new object[,]
                {
                    { 1, true, "HC-001", 1, null },
                    { 2, true, "HC-002", 1, null },
                    { 3, true, "HC-004", 1, null },
                    { 4, true, "HC-006", 1, null },
                    { 5, true, "HC-008", 1, null },
                    { 6, true, "HC-009", 1, null },
                    { 7, true, "HC-010", 1, null },
                    { 8, true, "HC-011", 1, null },
                    { 9, true, "HC-012", 1, null },
                    { 10, true, "HC-013", 1, null },
                    { 11, true, "HC-014", 1, null },
                    { 12, true, "HC-020", 1, null },
                    { 13, true, "HC-021", 1, null },
                    { 14, true, "HC-022", 1, null },
                    { 15, true, "HC-023", 1, null },
                    { 16, true, "HC-024", 1, null },
                    { 17, true, "HC-025", 1, null },
                    { 18, true, "HC-026", 1, null },
                    { 19, true, "HC-027", 1, null },
                    { 20, true, "HC-028", 1, null },
                    { 21, true, "HC-029", 1, null },
                    { 22, true, "HC-030", 1, null },
                    { 23, true, "SC-001", 1, 1000 },
                    { 24, true, "SC-004", 1, 500 },
                    { 25, true, "SC-018", 1, 400 },
                    { 26, true, "SC-019", 1, 300 },
                    { 27, true, "SC-014", 1, 200 },
                    { 28, true, "SC-002", 1, 100 },
                    { 29, true, "SC-011", 1, 60 },
                    { 30, true, "SC-020", 1, 40 },
                    { 31, true, "SC-015", 1, 20 },
                    { 32, true, "SC-009", 1, 10 },
                    { 33, true, "SC-021", 1, 50 },
                    { 34, true, "SC-022", 1, 2000 },
                    { 35, true, "SC-023", 1, 20 }
                });

            migrationBuilder.CreateIndex(
                name: "ix_assignments_day_pattern_id",
                table: "assignments",
                column: "day_pattern_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_hall_id",
                table: "assignments",
                column: "hall_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_instructor_id",
                table: "assignments",
                column: "instructor_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_section_id",
                table: "assignments",
                column: "section_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_version_id_section_id",
                table: "assignments",
                columns: new[] { "version_id", "section_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_clash_group_course_courses_id",
                table: "clash_group_course",
                column: "courses_id");

            migrationBuilder.CreateIndex(
                name: "ix_clash_groups_name",
                table: "clash_groups",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_constraint_templates_name",
                table: "constraint_templates",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_course_codes_code",
                table: "course_codes",
                column: "code");

            migrationBuilder.CreateIndex(
                name: "ix_course_codes_course_group_id",
                table: "course_codes",
                column: "course_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_course_group_fixed_hall_fixed_halls_id",
                table: "course_group_fixed_hall",
                column: "fixed_halls_id");

            migrationBuilder.CreateIndex(
                name: "ix_course_groups_label",
                table: "course_groups",
                column: "label",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_day_patterns_code",
                table: "day_patterns",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_eligibilities_course_group_id",
                table: "eligibilities",
                column: "course_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_eligibilities_instructor_id_course_group_id_source_term_id",
                table: "eligibilities",
                columns: new[] { "instructor_id", "course_group_id", "source", "term_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_eligibilities_term_id",
                table: "eligibilities",
                column: "term_id");

            migrationBuilder.CreateIndex(
                name: "ix_hall_aliases_alias",
                table: "hall_aliases",
                column: "alias",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_hall_aliases_hall_id",
                table: "hall_aliases",
                column: "hall_id");

            migrationBuilder.CreateIndex(
                name: "ix_halls_code",
                table: "halls",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_instructor_aliases_alias",
                table: "instructor_aliases",
                column: "alias",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_instructor_aliases_instructor_id",
                table: "instructor_aliases",
                column: "instructor_id");

            migrationBuilder.CreateIndex(
                name: "ix_instructor_preferences_instructor_id_term_id",
                table: "instructor_preferences",
                columns: new[] { "instructor_id", "term_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_instructor_preferences_term_id",
                table: "instructor_preferences",
                column: "term_id");

            migrationBuilder.CreateIndex(
                name: "ix_instructor_unavailabilities_instructor_id",
                table: "instructor_unavailabilities",
                column: "instructor_id");

            migrationBuilder.CreateIndex(
                name: "ix_instructor_unavailabilities_term_id",
                table: "instructor_unavailabilities",
                column: "term_id");

            migrationBuilder.CreateIndex(
                name: "ix_instructors_name",
                table: "instructors",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_offerings_course_group_id",
                table: "offerings",
                column: "course_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_offerings_term_id_course_group_id",
                table: "offerings",
                columns: new[] { "term_id", "course_group_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_plan_courses_course_group_id",
                table: "plan_courses",
                column: "course_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_plan_courses_plan_program_year_level",
                table: "plan_courses",
                columns: new[] { "plan", "program", "year_level" });

            migrationBuilder.CreateIndex(
                name: "ix_rule_settings_template_id_rule_id",
                table: "rule_settings",
                columns: new[] { "template_id", "rule_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sections_offering_id_number",
                table: "sections",
                columns: new[] { "offering_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_terms_name",
                table: "terms",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_timetable_versions_term_id",
                table: "timetable_versions",
                column: "term_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assignments");

            migrationBuilder.DropTable(
                name: "clash_group_course");

            migrationBuilder.DropTable(
                name: "course_codes");

            migrationBuilder.DropTable(
                name: "course_group_fixed_hall");

            migrationBuilder.DropTable(
                name: "eligibilities");

            migrationBuilder.DropTable(
                name: "hall_aliases");

            migrationBuilder.DropTable(
                name: "instructor_aliases");

            migrationBuilder.DropTable(
                name: "instructor_preferences");

            migrationBuilder.DropTable(
                name: "instructor_unavailabilities");

            migrationBuilder.DropTable(
                name: "plan_courses");

            migrationBuilder.DropTable(
                name: "rank_limits");

            migrationBuilder.DropTable(
                name: "rule_settings");

            migrationBuilder.DropTable(
                name: "time_slots");

            migrationBuilder.DropTable(
                name: "day_patterns");

            migrationBuilder.DropTable(
                name: "sections");

            migrationBuilder.DropTable(
                name: "timetable_versions");

            migrationBuilder.DropTable(
                name: "clash_groups");

            migrationBuilder.DropTable(
                name: "halls");

            migrationBuilder.DropTable(
                name: "instructors");

            migrationBuilder.DropTable(
                name: "constraint_templates");

            migrationBuilder.DropTable(
                name: "offerings");

            migrationBuilder.DropTable(
                name: "course_groups");

            migrationBuilder.DropTable(
                name: "terms");
        }
    }
}
